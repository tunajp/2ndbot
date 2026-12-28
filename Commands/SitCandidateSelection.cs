using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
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
        // 名前取得はリンクセット多様性+近傍優先で選ぶため、件数を
        // 増やしても実在の椅子が枠に入りやすくなる (実地で60件では
        // 座席名ゼロだった)。名前はキャッシュされ再取得しない。
        internal const int MaxNameFetch = 120;
        internal const int MaxNameLength = 32;
        // 候補の中で座席らしい名前へ確保する枠数。
        internal const int SeatReservedSlots = 4;

        // 周囲プリム1件分の入力。X/Y/Z はワールド座標へ合成済み。
        // Name は取得できていれば生の名前 (ここでサニタイズする)。
        internal sealed record PrimInput(uint LocalId, uint RootLocalId, UUID Id,
            float X, float Y, float Z, bool Attached, bool Resolved, string? Name);

        internal sealed record Candidate(string Key, UUID Id, uint LocalId,
            string Name, string NameClass, double DistanceFromBot,
            double? DistanceFromSpeaker, string? DirectionFromSpeaker,
            string? DirectionFromBot, double HeightFromBot = 0) {
            internal double EffectiveDistance => this.DistanceFromSpeaker ?? this.DistanceFromBot;
            // rezzer/配布物らしい名前は座席そのものとして扱わない。
            internal bool SeatLike => this.NameClass is "seat" or "sit"
                && !IsRezLikeName(this.Name);
        }

        // NearbySeatNames は候補外も含む近傍代表の座席名件数。
        // 候補に座席が入らない原因 (名前未取得かランキングか) を
        // 診断ログで切り分けるため。
        internal sealed record Snapshot(IReadOnlyList<Candidate> Candidates,
            int NearbyPrims, int OccupiedExcluded, int AttachedExcluded,
            int NameRequested, int NameReceived, string? SkipReason,
            int NearbySeatNames = 0,
            bool SpeakerSeated = false,
            string SpeakerPositionSource = "direct") {
            // 話者位置が方向・距離判定に使えるか。座席プリム経由で
            // 合成できた場合も信頼できる。解決できない場合は推測しない。
            internal bool SpeakerReliable =>
                this.SpeakerPositionSource is "direct" or "parent-chain";
        }

        // 発言から決定的に抽出した方向指定。Primary は話者基準の
        // right/left/front/behind、Beside は隣・横 (左右不問)。
        internal sealed record DirectionHint(string? Primary, bool Beside) {
            internal static readonly DirectionHint None = new(null, false);
            internal bool HasAny => this.Primary != null || this.Beside;
        }

        // 座席そのものではなく rezzer/配布物らしい名前か。実地事例
        // (2026-12-28) は「... Lawn Chair rez version」が座席扱いで
        // 約10m先のフォールバック先に選ばれた。語境界で判定し、
        // 推測で除外語を広げすぎない (診断ログの rezLike 件数で
        // 実データを見てから調整する)。
        private static readonly Regex rezLikeName = new(
            @"\b(rez|rezzer|rezzing|rezzed|version|unpack|unpacked)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        internal static bool IsRezLikeName(string? name) =>
            !string.IsNullOrEmpty(name) && rezLikeName.IsMatch(name);

        // ランキング用の実効クラス。rez系の座席名は other 扱いに
        // 落とし、座席枠確保や近さボーナスで実在の椅子を押し出さない。
        private static string EffectiveNameClass(string? name) {
            string nameClass = PrimSurveyDiagnostics.ClassifyName(name);
            return nameClass is "seat" or "sit" && IsRezLikeName(name)
                ? "other" : nameClass;
        }

        private static bool IsSeatLikeName(string? name) =>
            EffectiveNameClass(name) is "seat" or "sit";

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
                int nameRequested, int nameReceived,
                bool speakerSeated = false,
                string speakerPositionSource = "direct") {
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
                    .OrderBy(u => ClassRank(EffectiveNameClass(u.Prim.Name)))
                    .ThenBy(u => u.Speaker ?? u.Bot)
                    .First())
                .ToList();
            int nearbySeatNames = representatives.Count(u =>
                IsSeatLikeName(u.Prim.Name));
            double Score((PrimInput Prim, double Bot, double? Speaker) u) =>
                (u.Speaker ?? u.Bot)
                - ClassBonus(EffectiveNameClass(u.Prim.Name));
            // 近い順だけだと装飾プリムで枠が埋まり実在の椅子が
            // 入らない (実地 seat=0/8)。座席らしい名前へ枠を確保し、
            // 残りを近い順で埋めて、提示順は距離順に戻す。
            var selected = new List<(PrimInput Prim, double Bot, double? Speaker)>();
            var selectedRoots = new HashSet<uint>();
            foreach (var u in representatives
                    .Where(u => IsSeatLikeName(u.Prim.Name))
                    .OrderBy(u => u.Speaker ?? u.Bot).ThenBy(u => u.Bot)
                    .Take(SeatReservedSlots)) {
                selected.Add(u);
                selectedRoots.Add(u.Prim.RootLocalId);
            }
            foreach (var u in representatives.OrderBy(Score).ThenBy(u => u.Bot)) {
                if (selected.Count >= MaxCandidates) break;
                if (!selectedRoots.Add(u.Prim.RootLocalId)) continue;
                selected.Add(u);
            }
            var ranked = selected
                .OrderBy(u => u.Speaker ?? u.Bot)
                .ThenBy(u => ClassRank(EffectiveNameClass(u.Prim.Name)))
                .ThenBy(u => u.Bot)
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
                    Direction(botForward, botPosition, u.Prim.X, u.Prim.Y),
                    u.Prim.Z - botPosition.Z));
            }
            return new Snapshot(candidates, nearby, occupiedExcluded,
                attachedExcluded, nameRequested, nameReceived, null,
                nearbySeatNames, speakerSeated,
                speakerPosition == null && speakerPositionSource == "direct"
                    ? "missing" : speakerPositionSource);
        }

        private static readonly Regex rightWord = new(
            @"右|みぎ|\bright\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex leftWord = new(
            @"左|ひだり|\bleft\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex frontWord = new(
            @"正面|目の前|手前|前の(椅子|席|ソファ|ベンチ)|\bin front\b|\bfront\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex behindWord = new(
            @"後ろ|うしろ|後方|\bbehind\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex besideWord = new(
            @"隣|横|近く|そば|\bbeside\b|\bnext to\b|\bnear me\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // 発言から方向指定を決定的に抽出する。左右両方など相反する
        // 指定は Primary を立てない (曖昧として聞き返す)。
        internal static DirectionHint ExtractDirectionHint(string? message) {
            string text = message ?? "";
            var primaries = new List<string>();
            if (rightWord.IsMatch(text)) primaries.Add("right");
            if (leftWord.IsMatch(text)) primaries.Add("left");
            if (frontWord.IsMatch(text)) primaries.Add("front");
            if (behindWord.IsMatch(text)) primaries.Add("behind");
            return new DirectionHint(
                primaries.Count == 1 ? primaries[0] : null,
                besideWord.IsMatch(text));
        }

        // 明確化の答えが元の方向指定を上書きする
        // (「横の椅子」→「右の椅子がいいな」= right + beside)。
        internal static DirectionHint MergeDirectionHint(
                DirectionHint original, DirectionHint answer) =>
            new(answer.Primary ?? original.Primary,
                original.Beside || answer.Beside);

        // コード判定で確定できる場合だけ候補を返す。
        // 方向指定があれば話者基準の相対方向と話者距離で絞ってから、
        // 単一/明確な最寄りだけ確定する。方向候補が無ければ反対側を
        // 勝手に選ばず曖昧として聞き返す。
        // 指定なしは従来どおり: 候補1件 / 最寄りが明確 (3m以内で
        // 2倍以上近い) / 話者の隣 (2.5m以内で2m以上離れている)。
        internal static Candidate? CodeDetermined(IReadOnlyList<Candidate> candidates,
                out string reason) =>
            CodeDetermined(candidates, DirectionHint.None, out reason);

        internal static Candidate? CodeDetermined(IReadOnlyList<Candidate> candidates,
                DirectionHint hint, out string reason) {
            reason = "ambiguous";
            if (candidates.Count == 0) { reason = "no-candidates"; return null; }
            if (hint.HasAny) return CodeDeterminedByDirection(candidates, hint, out reason);
            if (candidates.Count == 1) { reason = "single"; return candidates[0]; }
            var ordered = candidates.OrderBy(c => c.EffectiveDistance).ToList();
            var top = ordered[0];
            var second = ordered[1];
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

        private static Candidate? CodeDeterminedByDirection(
                IReadOnlyList<Candidate> candidates, DirectionHint hint,
                out string reason) {
            // 別フロアの椅子を方向だけで選ばないよう高さ差も見る。
            var pool = candidates
                .Where(c => Math.Abs(c.HeightFromBot) <= 3)
                .ToList();
            if (hint.Primary != null) {
                // 「ボクの右」は話者基準。話者方向が取れない候補は
                // BOT基準で代用せず、方向では確定しない。
                pool = pool.Where(c => c.DirectionFromSpeaker == hint.Primary).ToList();
                if (pool.Count == 0) { reason = "no-direction-candidate"; return null; }
            }
            if (hint.Beside) {
                pool = pool.Where(c => c.DistanceFromSpeaker is <= 3.5).ToList();
                if (pool.Count == 0) { reason = "no-beside-candidate"; return null; }
            }
            // 座席らしい名前の候補があればそちらへ絞る (名前は補助)。
            var seatPool = pool.Where(c => c.SeatLike).ToList();
            if (seatPool.Count > 0) pool = seatPool;
            var ordered = pool
                .OrderBy(c => c.DistanceFromSpeaker ?? c.DistanceFromBot)
                .ThenBy(c => c.DistanceFromBot)
                .ToList();
            string prefix = hint.Primary != null ? "direction-" + hint.Primary
                : "beside";
            if (ordered.Count == 1) { reason = prefix + "-single"; return ordered[0]; }
            double topDist = ordered[0].DistanceFromSpeaker ?? ordered[0].DistanceFromBot;
            double secondDist = ordered[1].DistanceFromSpeaker ?? ordered[1].DistanceFromBot;
            // 確認要約で相手が却下できるため、方向が合っていて
            // 話者に明確に近いものは確定してよい。
            if (topDist <= 4 && secondDist - topDist >= 0.5) {
                reason = prefix + "-nearest";
                return ordered[0];
            }
            reason = "ambiguous-" + prefix;
            return null;
        }

        // 聞き返しを繰り返さず BOT 自身の近くの椅子へ倒してよいか。
        // 方向候補が無い・話者位置が信頼できない場合は、同じ判定を
        // やり直しても結果は変わらない。聞き返し後も曖昧な場合も、
        // 3回目の同じ質問はしない。倒した先でも L2 確認は必須で、
        // 確認文で実対象を明示する (呼び出し側)。
        internal static bool ShouldFallbackNearBot(string codeReason,
                int clarifyAttempts, bool speakerReliable) =>
            codeReason is "no-direction-candidate" or "no-beside-candidate"
                || !speakerReliable
                || clarifyAttempts >= 1;

        // フォールバック先は座席らしい名前で、BOTから10m以内、
        // 高さが大きく違わない候補だけ。占有中の席は候補生成で
        // 除外済みで、実行時にも再検証される。話者3.5m以内の
        // 候補があれば BOT 近くの遠い候補より優先する (実地事例:
        // beside=4 あるのに約10m先の候補が選ばれた)。座席らしい
        // 候補が無ければ倒さない (装飾プリム等へ勝手に座らない)。
        internal sealed record FallbackChoice(Candidate Candidate,
            bool BesideSpeaker);

        internal static FallbackChoice? FallbackCandidate(
                IReadOnlyList<Candidate> candidates) {
            var pool = candidates
                .Where(c => c.SeatLike && c.DistanceFromBot <= 10
                    && Math.Abs(c.HeightFromBot) <= 3)
                .ToList();
            var beside = pool
                .Where(c => c.DistanceFromSpeaker is <= 3.5)
                .OrderBy(c => c.DistanceFromSpeaker)
                .ThenBy(c => c.DistanceFromBot)
                .FirstOrDefault();
            if (beside != null) return new FallbackChoice(beside, true);
            var nearBot = pool.OrderBy(c => c.DistanceFromBot).FirstOrDefault();
            return nearBot == null ? null : new FallbackChoice(nearBot, false);
        }

        internal static Candidate? FallbackNearBot(
                IReadOnlyList<Candidate> candidates) =>
            FallbackCandidate(candidates)?.Candidate;

        // フォールバック時の確認要約。指定の席ではないことを明示し、
        // 距離と方向も入れて依頼者が却下できるようにする。話者近く
        // の候補へ倒した場合はその実態に合った言い方にする。
        internal static (string Ja, string En) SummaryFallback(Candidate candidate,
                DirectionHint? hint = null, bool besideSpeaker = false) {
            string nameJa = candidate.Name.Length > 0 ? candidate.Name : "近くの椅子";
            string nameEn = candidate.Name.Length > 0 ? candidate.Name : "the nearby chair";
            string indicatedJa = hint?.Primary switch {
                "right" => "右の席",
                "left" => "左の席",
                "front" => "手前の席",
                "behind" => "後ろの席",
                _ => "指定の席"
            };
            string indicatedEn = hint?.Primary switch {
                "right" => "the seat on your right",
                "left" => "the seat on your left",
                "front" => "the seat in front of you",
                "behind" => "the seat behind you",
                _ => "the seat you indicated"
            };
            if (besideSpeaker) {
                string directionJa = DirectionJa(candidate.DirectionFromSpeaker);
                int speakerMeters = Math.Max(1, (int)Math.Round(
                    candidate.DistanceFromSpeaker ?? candidate.DistanceFromBot));
                string jaBeside = indicatedJa + "は特定できなかったので、近くの"
                    + nameJa + "（約" + speakerMeters + "m先"
                    + (directionJa.Length > 0 ? "、" + directionJa : "")
                    + "）に座る";
                string enBeside = "sitting on " + nameEn + " near you (about "
                    + speakerMeters + "m away"
                    + (candidate.DirectionFromSpeaker != null
                        ? ", " + candidate.DirectionFromSpeaker : "")
                    + ") because I could not identify " + indicatedEn;
                return (jaBeside, enBeside);
            }
            int meters = Math.Max(1, (int)Math.Round(candidate.DistanceFromBot));
            string directionJaBot = DirectionJa(candidate.DirectionFromBot);
            string ja = indicatedJa + "を特定できなかったので、ボクの近くの"
                + nameJa + "（約" + meters + "m先"
                + (directionJaBot.Length > 0 ? "、" + directionJaBot : "") + "）に座る";
            string en = "sitting on " + nameEn + " near me (about " + meters
                + "m away"
                + (candidate.DirectionFromBot != null
                    ? ", " + candidate.DirectionFromBot : "")
                + ") because I could not identify " + indicatedEn;
            return (ja, en);
        }

        // 名前取得対象の選択。近い順だけだと1つの装飾リンクセットの
        // 子プリムで枠が埋まるため、まずリンクセット代表 (最も近い
        // プリム) を話者/BOT近傍順に取り、残りを近い順で埋める。
        internal sealed record NameFetchInput(uint LocalId, uint RootLocalId,
            double DistanceFromBot, double? DistanceFromSpeaker);

        internal static IReadOnlyList<uint> SelectNameFetch(
                IReadOnlyList<NameFetchInput> inputs, int limit) {
            double Score(NameFetchInput u) =>
                Math.Min(u.DistanceFromBot, u.DistanceFromSpeaker ?? u.DistanceFromBot);
            var selected = new List<uint>();
            var seen = new HashSet<uint>();
            foreach (var u in inputs
                    .GroupBy(u => u.RootLocalId)
                    .Select(group => group.OrderBy(Score).First())
                    .OrderBy(Score)) {
                if (selected.Count >= limit) break;
                if (seen.Add(u.LocalId)) selected.Add(u.LocalId);
            }
            foreach (var u in inputs.OrderBy(Score)) {
                if (selected.Count >= limit) break;
                if (seen.Add(u.LocalId)) selected.Add(u.LocalId);
            }
            return selected;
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

        static string NearestSpeakerBand(Snapshot snapshot) {
            double? nearest = snapshot.Candidates
                .Select(c => c.DistanceFromSpeaker)
                .Where(d => d != null)
                .Min();
            return nearest switch {
                null => "none",
                <= 2 => "very-close",
                <= 5 => "close",
                <= 10 => "a-little-away",
                _ => "far"
            };
        }

        internal static string Diagnostic(Snapshot snapshot, string result,
                string reason) {
            int DirectionCount(string direction) =>
                snapshot.Candidates.Count(c => c.DirectionFromSpeaker == direction);
            return "intent: sit-candidates candidates=" + snapshot.Candidates.Count
                + " seat=" + snapshot.Candidates.Count(c => c.SeatLike)
                + " nearbySeatNames=" + snapshot.NearbySeatNames
                + " dir=[right:" + DirectionCount("right")
                + ",left:" + DirectionCount("left")
                + ",front:" + DirectionCount("front")
                + ",behind:" + DirectionCount("behind")
                + ",unknown:" + snapshot.Candidates.Count(
                    c => c.DirectionFromSpeaker == null) + "]"
                + " beside=" + snapshot.Candidates.Count(
                    c => c.DistanceFromSpeaker is <= 3.5)
                + " rezLike=" + snapshot.Candidates.Count(
                    c => IsRezLikeName(c.Name))
                + " nearbyPrims=" + snapshot.NearbyPrims
                + " occupiedExcluded=" + snapshot.OccupiedExcluded
                + " attachedExcluded=" + snapshot.AttachedExcluded
                + " names=" + snapshot.NameReceived + "/" + snapshot.NameRequested
                + " speakerSeated=" + snapshot.SpeakerSeated
                + " speakerPos=" + snapshot.SpeakerPositionSource
                + " nearestSpeakerBand=" + NearestSpeakerBand(snapshot)
                + " result=" + result + " reason=" + reason;
        }
    }
}
