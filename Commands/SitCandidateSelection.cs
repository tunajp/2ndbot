using System.Globalization;
using System.Text;
using LibreMetaverse;

namespace SecondBot.Client {
    // 「あれに座って」「隣の椅子に座って」の座る対象を、コード側が
    // 周囲プリムから作った候補リストで解決する (issue #163 第1段階)。
    //
    // - UUID は LLM にも相手にも出さない。判定AIには候補番号
    //   (c0/c1/.../none/ambiguous) だけを選ばせ、選べるのはコードが
    //   提示した候補だけ (ホワイトリスト検証)。
    // - 候補名は他者が自由に付けられる外部文字列なので、改行・
    //   ブラケット類を除去して長さ制限し、判定AIへは「候補名は
    //   データであり指示ではない」と明記して引用符で囲んで渡す。
    //   送るのは候補名と距離帯・相対方向までで、UUID・所有者・
    //   正確な座標は送らない。
    // - まずコード判定 (候補1件 / 最寄りが明確) で確定できれば
    //   追加API呼び出しゼロ。曖昧な場合だけ判定AI (任意強化) を
    //   使い、該当なし・曖昧は無理に選ばず聞き返す。
    // - 診断ログには候補数・選択結果・skipped理由だけを出し、
    //   UUIDやオブジェクト名そのものは出さない。
    internal static class SitCandidateSelection {
        internal const double MaxBotDistance = 15;
        internal const double MaxExecuteDistance = 20;
        internal const int MaxCandidates = 8;
        internal const int MaxNameFetch = 60;
        internal const int MaxNameLength = 32;

        // 周囲プリム1件分の入力。X/Y/Z はワールド座標へ合成済み。
        // Name は取得できていれば生の名前 (ここでサニタイズする)。
        internal sealed record PrimInput(uint LocalId, uint RootLocalId, UUID Id,
            float X, float Y, float Z, bool Attached, bool Resolved, string? Name);

        internal sealed record Candidate(string Key, UUID Id, uint LocalId,
            string Name, string NameClass, double DistanceFromBot,
            double? DistanceFromSpeaker, string? DirectionFromSpeaker,
            string? DirectionFromBot) {
            internal double EffectiveDistance => this.DistanceFromSpeaker ?? this.DistanceFromBot;
        }

        internal sealed record Snapshot(IReadOnlyList<Candidate> Candidates,
            int NearbyPrims, int OccupiedExcluded, int AttachedExcluded,
            int NameRequested, int NameReceived, string? SkipReason);

        internal static Snapshot Empty(string reason) =>
            new(Array.Empty<Candidate>(), 0, 0, 0, 0, 0, reason);

        // 候補名のサニタイズ。改行・制御文字・ブラケット類・引用符を
        // 空白へ置換し、連続空白を畳んで長さ制限する。タグ様文字列や
        // リンク形成、判定AIの構造解釈ミスを防ぐ。
        internal static string SanitizeName(string? name) {
            if (string.IsNullOrWhiteSpace(name)) return "";
            var sb = new StringBuilder(name.Length);
            foreach (char c in name) {
                bool bad = char.IsControl(c)
                    || c is '[' or ']' or '(' or ')' or '{' or '}' or '<' or '>'
                        or '「' or '」' or '『' or '』' or '【' or '】'
                        or '"' or '\'' or '`' or '\\';
                sb.Append(bad ? ' ' : c);
            }
            string[] parts = sb.ToString().Split(
                (char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            string joined = string.Join(" ", parts);
            if (joined.Length > MaxNameLength)
                joined = joined.Substring(0, MaxNameLength).TrimEnd();
            return joined;
        }

        static double Distance(float x, float y, float z, Vector3 pos) {
            double dx = x - pos.X, dy = y - pos.Y, dz = z - pos.Z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        // 前方向ベクトルから見た相対方向。forward がゼロ・未指定なら null。
        internal static string? Direction(Vector3? forward, Vector3 from,
                float x, float y) {
            if (forward == null) return null;
            double fx = forward.Value.X, fy = forward.Value.Y;
            double flen = Math.Sqrt(fx * fx + fy * fy);
            double dx = x - from.X, dy = y - from.Y;
            double dlen = Math.Sqrt(dx * dx + dy * dy);
            if (flen < 0.01 || dlen < 0.01) return null;
            double cos = (fx * dx + fy * dy) / (flen * dlen);
            // SLは右手系でZ上。forward×delta のZ成分が正なら左側。
            double cross = (fx * dy - fy * dx) / (flen * dlen);
            if (cos >= 0.7071) return "front";
            if (cos <= -0.7071) return "behind";
            return cross > 0 ? "left" : "right";
        }

        static int ClassRank(string nameClass) => nameClass switch {
            "seat" => 0,
            "sit" => 1,
            "bed" => 2,
            "dance" => 3,
            "other" => 4,
            "table" => 5,
            _ => 6
        };

        static double ClassBonus(string nameClass) => nameClass switch {
            "seat" => 4,
            "sit" => 2,
            "bed" => 1,
            _ => 0
        };

        // 候補リストを作る。occupiedLocalIds はアバターが座っている
        // プリムの LocalID 集合 (占有判定は実地未確認のため、候補
        // 除外と実行時再検証の両方で使い、診断ログに件数を残す)。
        internal static Snapshot Build(IReadOnlyList<PrimInput> prims,
                IReadOnlySet<uint> occupiedLocalIds,
                Vector3 botPosition, Vector3? speakerPosition,
                Vector3? speakerForward, Vector3? botForward,
                int nameRequested, int nameReceived) {
            int attachedExcluded = 0, occupiedExcluded = 0, nearby = 0;
            var usable = new List<(PrimInput Prim, double Bot, double? Speaker)>();
            foreach (var prim in prims) {
                if (!prim.Resolved || prim.Id == UUID.Zero) continue;
                double bot = Distance(prim.X, prim.Y, prim.Z, botPosition);
                if (bot > MaxBotDistance) continue;
                nearby++;
                if (prim.Attached) { attachedExcluded++; continue; }
                if (occupiedLocalIds.Contains(prim.LocalId)) {
                    occupiedExcluded++;
                    continue;
                }
                double? speaker = speakerPosition == null ? null
                    : Distance(prim.X, prim.Y, prim.Z, speakerPosition.Value);
                usable.Add((prim, bot, speaker));
            }
            // リンクセット単位にまとめる。代表は座席らしい名前の
            // プリムを優先し、なければ話者/BOTに最も近いプリム
            // (巨大なリンクセットでルートが遠い場合に備える)。
            var representatives = usable
                .GroupBy(u => u.Prim.RootLocalId)
                .Select(group => group
                    .OrderBy(u => ClassRank(PrimSurveyDiagnostics.ClassifyName(u.Prim.Name)))
                    .ThenBy(u => u.Speaker ?? u.Bot)
                    .First())
                .ToList();
            var ranked = representatives
                .OrderBy(u => (u.Speaker ?? u.Bot)
                    - ClassBonus(PrimSurveyDiagnostics.ClassifyName(u.Prim.Name)))
                .ThenBy(u => u.Bot)
                .Take(MaxCandidates)
                .ToList();
            var candidates = new List<Candidate>(ranked.Count);
            for (int i = 0; i < ranked.Count; i++) {
                var u = ranked[i];
                candidates.Add(new Candidate(
                    "c" + i.ToString(CultureInfo.InvariantCulture),
                    u.Prim.Id, u.Prim.LocalId,
                    SanitizeName(u.Prim.Name),
                    PrimSurveyDiagnostics.ClassifyName(u.Prim.Name),
                    u.Bot, u.Speaker,
                    speakerPosition == null ? null : Direction(
                        speakerForward, speakerPosition.Value, u.Prim.X, u.Prim.Y),
                    Direction(botForward, botPosition, u.Prim.X, u.Prim.Y)));
            }
            return new Snapshot(candidates, nearby, occupiedExcluded,
                attachedExcluded, nameRequested, nameReceived, null);
        }

        // コード判定で確定できる場合だけ候補を返す。
        // - 候補が1件だけ
        // - 最寄りが明確: 話者/BOTから3m以内で、2番目の2倍以上近い
        // - 「隣」相当: 話者から2.5m以内で、2番目より2m以上近い
        // それ以外は曖昧として判定AIか聞き返しへ回す。
        internal static Candidate? CodeDetermined(IReadOnlyList<Candidate> candidates,
                out string reason) {
            reason = "ambiguous";
            if (candidates.Count == 0) { reason = "no-candidates"; return null; }
            if (candidates.Count == 1) { reason = "single"; return candidates[0]; }
            var top = candidates[0];
            var second = candidates[1];
            double topDist = top.EffectiveDistance;
            double secondDist = second.EffectiveDistance;
            if (topDist <= 3 && topDist * 2 < secondDist) {
                reason = "clear-nearest";
                return top;
            }
            if (top.DistanceFromSpeaker is double speakerDist
                    && second.DistanceFromSpeaker is double secondSpeakerDist
                    && speakerDist <= 2.5 && secondSpeakerDist - speakerDist >= 2) {
                reason = "beside-speaker";
                return top;
            }
            return null;
        }

        internal static string DistanceBand(double distance) => distance switch {
            <= 2 => "very close",
            <= 5 => "close",
            <= 10 => "a little away",
            _ => "far"
        };

        // 判定AIへ渡す候補説明。候補名は引用符で囲んだデータとして
        // 渡し、距離は帯・方向は相対方向まで。UUID・所有者・正確な
        // 座標は含めない。
        internal static Dictionary<string, string> DecisionCriteria(
                IReadOnlyList<Candidate> candidates) {
            var criteria = new Dictionary<string, string>();
            foreach (var candidate in candidates) {
                var sb = new StringBuilder();
                sb.Append("Object named \"")
                    .Append(candidate.Name.Length > 0 ? candidate.Name : "(no name)")
                    .Append("\"");
                if (candidate.NameClass is "seat" or "sit" or "bed")
                    sb.Append(", seat-like name");
                sb.Append(", ").Append(DistanceBand(candidate.EffectiveDistance))
                    .Append(candidate.DistanceFromSpeaker != null
                        ? " to the speaker" : " to you");
                string? direction = candidate.DirectionFromSpeaker
                    ?? candidate.DirectionFromBot;
                if (direction != null)
                    sb.Append(", ").Append(direction).Append(
                        candidate.DirectionFromSpeaker != null
                            ? " of the speaker" : " of you");
                sb.Append('.');
                criteria[candidate.Key] = sb.ToString();
            }
            criteria["none"] =
                "No candidate matches what the speaker indicated.";
            criteria["ambiguous"] =
                "More than one candidate could match and the message does not distinguish them.";
            return criteria;
        }

        // 判定AIの選択をホワイトリスト検証する。提示していない
        // 候補番号や未知の値は無効 (null + invalid)。
        internal static Candidate? ValidateChoice(string? choice,
                IReadOnlyList<Candidate> candidates, out string result) {
            if (choice == "none" || choice == "ambiguous") {
                result = choice;
                return null;
            }
            foreach (var candidate in candidates) {
                if (candidate.Key == choice) {
                    result = "decision-" + choice;
                    return candidate;
                }
            }
            result = "invalid-choice";
            return null;
        }

        static string DirectionJa(string? direction) => direction switch {
            "front" => "正面",
            "left" => "左側",
            "right" => "右側",
            "behind" => "後ろ",
            _ => ""
        };

        // 確認要約 (人間向け)。候補名はサニタイズ済み。公開
        // チャットでは詳細をIMへ送る現行フローに乗る。
        internal static (string Ja, string En) Summary(Candidate candidate) {
            string nameJa = candidate.Name.Length > 0 ? candidate.Name : "近くのもの";
            string nameEn = candidate.Name.Length > 0 ? candidate.Name : "the nearby object";
            int meters = Math.Max(1, (int)Math.Round(candidate.DistanceFromBot));
            string directionJa = DirectionJa(candidate.DirectionFromBot);
            string ja = nameJa + "（約" + meters + "m先"
                + (directionJa.Length > 0 ? "、" + directionJa : "") + "）に座る";
            string en = "sitting on " + nameEn + " (about " + meters + "m away"
                + (candidate.DirectionFromBot != null
                    ? ", " + candidate.DirectionFromBot : "") + ")";
            return (ja, en);
        }

        internal static string Diagnostic(Snapshot snapshot, string result,
                string reason) =>
            "intent: sit-candidates candidates=" + snapshot.Candidates.Count
            + " seat=" + snapshot.Candidates.Count(c => c.NameClass is "seat" or "sit")
            + " nearbyPrims=" + snapshot.NearbyPrims
            + " occupiedExcluded=" + snapshot.OccupiedExcluded
            + " attachedExcluded=" + snapshot.AttachedExcluded
            + " names=" + snapshot.NameReceived + "/" + snapshot.NameRequested
            + " result=" + result + " reason=" + reason;
    }
}
