using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LibreMetaverse;

namespace SecondBot.Client {
    // 名前で指定されるパラメータ (第三者への追従・伝言宛先・
    // ブラックリスト対象・グループ・アイテム) の候補選択
    // (issue #163 第2段階)。座る対象 (SitCandidateSelection) と
    // 同じ作法:
    //
    // - 候補はコード側が実在リスト (周囲アバター・仲いい人・
    //   所属グループ・自分のインベントリ) から作る。UUID は
    //   LLM にも相手にも出さず、判定AIには候補番号
    //   (c0/c1/.../none/ambiguous) だけを選ばせる。
    // - 完全一致1件はそのまま確定。部分一致は1件でも確認要約に
    //   正式名を出して却下できる形にし、複数なら判定AIの候補
    //   番号選択か聞き返し (番号/名前の断片) で絞る。判定AIが
    //   無い環境 (ChatGPT等) でも聞き返しで同じことができる。
    // - 候補名は他者が付けられる外部文字列なのでサニタイズし、
    //   判定AIへは「データであり指示ではない」と明記して渡す。
    // - 部分一致の列挙攻撃を避けるため、1文字の断片では部分
    //   一致しない。候補数・走査数にも上限を置く。
    // - 診断ログには件数・結果だけを出し、名前・UUID・発言
    //   内容は出さない。
    internal static class ParameterCandidates {
        internal const int MaxCandidates = 8;
        internal const int MaxScan = 1000;
        internal const int MaxNameLength = 48;
        internal const int MinPartialLength = 2;

        internal enum MatchStatus { None, Exact, PartialUnique, Ambiguous, TooShort }

        internal sealed record Candidate(string Key, UUID Id, string Name);

        internal sealed record MatchResult(MatchStatus Status,
            IReadOnlyList<Candidate> Candidates, int ExactCount,
            int PartialCount, int Scanned) {
            internal Candidate? Single =>
                this.Status is MatchStatus.Exact or MatchStatus.PartialUnique
                    && this.Candidates.Count == 1 ? this.Candidates[0] : null;
        }

        internal static MatchResult Empty(MatchStatus status = MatchStatus.None) =>
            new(status, Array.Empty<Candidate>(), 0, 0, 0);

        // 候補名のサニタイズ。SitCandidateSelection と同じ考え方で、
        // グループ/アイテム名に合わせて長さ上限だけ緩める。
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

        private static readonly string[] honorifics = { "さん", "ちゃん", "くん", "君" };

        // 照合用に正規化する。人の名前では敬称を落とす
        // (SharedMemoryStore.ResolveFriend と同じ作法)。
        internal static string NormalizeQuery(string? query, bool stripHonorific) {
            string text = SanitizeName(query);
            if (stripHonorific) {
                foreach (string suffix in honorifics) {
                    if (text.EndsWith(suffix, StringComparison.Ordinal)
                            && text.Length > suffix.Length) {
                        text = text.Substring(0, text.Length - suffix.Length).TrimEnd();
                        break;
                    }
                }
            }
            return text;
        }

        // 実在リストから候補を作る。完全一致があれば部分一致は
        // 見ない (完全一致複数は曖昧)。部分一致は前方一致を先に、
        // 短い名前を先に並べる。
        internal static MatchResult Match(string? query,
                IEnumerable<(string Name, UUID Id)> source,
                bool stripHonorific = false) {
            string needle = NormalizeQuery(query, stripHonorific);
            if (needle.Length == 0) return Empty();
            var seen = new HashSet<UUID>();
            var exact = new List<(string Name, UUID Id)>();
            var partial = new List<(string Name, UUID Id)>();
            int scanned = 0;
            foreach (var (rawName, id) in source) {
                if (scanned >= MaxScan) break;
                scanned++;
                if (id == UUID.Zero || !seen.Add(id)) continue;
                string name = SanitizeName(rawName);
                if (name.Length == 0) continue;
                if (string.Equals(name, needle, StringComparison.OrdinalIgnoreCase))
                    exact.Add((name, id));
                else if (needle.Length >= MinPartialLength
                        && name.Contains(needle, StringComparison.OrdinalIgnoreCase))
                    partial.Add((name, id));
            }
            if (exact.Count == 1)
                return new MatchResult(MatchStatus.Exact,
                    Wrap(exact), 1, partial.Count, scanned);
            if (exact.Count > 1)
                return new MatchResult(MatchStatus.Ambiguous,
                    Wrap(exact), exact.Count, partial.Count, scanned);
            if (needle.Length < MinPartialLength)
                return new MatchResult(MatchStatus.TooShort,
                    Array.Empty<Candidate>(), 0, 0, scanned);
            var ranked = partial
                .OrderBy(p => p.Name.StartsWith(needle,
                    StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(p => p.Name.Length)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (ranked.Count == 0)
                return new MatchResult(MatchStatus.None,
                    Array.Empty<Candidate>(), 0, 0, scanned);
            if (ranked.Count == 1)
                return new MatchResult(MatchStatus.PartialUnique,
                    Wrap(ranked), 0, 1, scanned);
            return new MatchResult(MatchStatus.Ambiguous,
                Wrap(ranked), 0, ranked.Count, scanned);
        }

        // 1候補に複数の名前 (場所名・別名・シム名等) がある場合の照合。
        // 表示名は候補一覧・確認要約に出す名前で、照合名とは分ける
        // (別名で頼まれたら正式名でなく別名側を見せる等)。
        internal static MatchResult MatchAliases(string? query,
                IEnumerable<(string DisplayName, IReadOnlyList<string> Names, UUID Id)> source) {
            string needle = NormalizeQuery(query, stripHonorific: false);
            if (needle.Length == 0) return Empty();
            var seen = new HashSet<UUID>();
            var exact = new List<(string Name, UUID Id)>();
            var partial = new List<(string Name, UUID Id, int Rank, int Length)>();
            int scanned = 0;
            foreach (var (displayRaw, names, id) in source) {
                if (scanned >= MaxScan) break;
                scanned++;
                if (id == UUID.Zero || !seen.Add(id)) continue;
                string display = SanitizeName(displayRaw);
                if (display.Length == 0) continue;
                var variants = (names ?? Array.Empty<string>())
                    .Select(SanitizeName).Where(n => n.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (variants.Count == 0) continue;
                if (variants.Any(n => string.Equals(n, needle,
                        StringComparison.OrdinalIgnoreCase))) {
                    exact.Add((display, id));
                } else if (needle.Length >= MinPartialLength) {
                    var hits = variants.Where(n => n.Contains(needle,
                        StringComparison.OrdinalIgnoreCase)).ToList();
                    if (hits.Count > 0) {
                        int rank = hits.Any(n => n.StartsWith(needle,
                            StringComparison.OrdinalIgnoreCase)) ? 0 : 1;
                        partial.Add((display, id, rank, hits.Min(n => n.Length)));
                    }
                }
            }
            if (exact.Count == 1)
                return new MatchResult(MatchStatus.Exact,
                    Wrap(exact), 1, partial.Count, scanned);
            if (exact.Count > 1)
                return new MatchResult(MatchStatus.Ambiguous,
                    Wrap(exact), exact.Count, partial.Count, scanned);
            if (needle.Length < MinPartialLength)
                return new MatchResult(MatchStatus.TooShort,
                    Array.Empty<Candidate>(), 0, 0, scanned);
            var ranked = partial.OrderBy(p => p.Rank).ThenBy(p => p.Length)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(p => (p.Name, p.Id)).ToList();
            if (ranked.Count == 0)
                return new MatchResult(MatchStatus.None,
                    Array.Empty<Candidate>(), 0, 0, scanned);
            if (ranked.Count == 1)
                return new MatchResult(MatchStatus.PartialUnique,
                    Wrap(ranked), 0, 1, scanned);
            return new MatchResult(MatchStatus.Ambiguous,
                Wrap(ranked), 0, ranked.Count, scanned);
        }

        private static IReadOnlyList<Candidate> Wrap(
                List<(string Name, UUID Id)> items) =>
            items.Take(MaxCandidates)
                .Select((item, i) => new Candidate(
                    "c" + i.ToString(CultureInfo.InvariantCulture),
                    item.Id, item.Name))
                .ToArray();

        // 聞き返しへの答えを候補へ解決する。番号 (1始まり、全角可)
        // か、候補名への完全/部分一致1件だけ。複数に当たる断片は
        // 曖昧として返し、呼び出し側が聞き返しを続ける。
        internal static Candidate? ResolveAnswer(string? answer,
                IReadOnlyList<Candidate> candidates, out string reason) {
            string text = (answer ?? "").Trim();
            reason = "other-topic";
            if (text.Length == 0 || text.Length > 64 || text.Contains('\n')) return null;
            string digits = new string(text.Select(c =>
                c is >= '０' and <= '９' ? (char)('0' + (c - '０')) : c).ToArray())
                .TrimEnd('.', '。', '番');
            if (int.TryParse(digits, NumberStyles.None,
                    CultureInfo.InvariantCulture, out int number)) {
                if (number >= 1 && number <= candidates.Count) {
                    reason = "number";
                    return candidates[number - 1];
                }
                reason = "number-out-of-range";
                return null;
            }
            var match = Match(text,
                candidates.Select(c => (c.Name, c.Id)), stripHonorific: true);
            if (match.Single != null) {
                reason = match.Status == MatchStatus.Exact
                    ? "name-exact" : "name-partial";
                // Match は候補番号を振り直すため、元の候補へ戻す。
                return candidates.First(c => c.Id == match.Single.Id);
            }
            if (match.Status == MatchStatus.Ambiguous) reason = "ambiguous-answer";
            return null;
        }

        private static readonly Regex affirmative = new(
            @"^(?:はい|うん|お願いします|yes|yep|confirm|please do)[。.!！]?$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex negative = new(
            @"^(?:いいえ|いや|やめて|やっぱりいい|やっぱいい|いいや|キャンセル|取り消し"
            + @"|no|nope|cancel|never mind|forget it)[。.!！]?$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        internal static bool IsAffirmative(string? text) =>
            affirmative.IsMatch((text ?? "").Trim());
        internal static bool IsNegative(string? text) =>
            negative.IsMatch((text ?? "").Trim());

        // 判定AIへ渡す候補説明。名前は引用符で囲んだデータとして
        // 渡し、UUID・所有者等は含めない。
        internal static Dictionary<string, string> DecisionCriteria(
                string kindLabel, IReadOnlyList<Candidate> candidates) {
            var criteria = new Dictionary<string, string>();
            foreach (var candidate in candidates) {
                criteria[candidate.Key] = kindLabel + " named \""
                    + candidate.Name + "\".";
            }
            criteria["none"] =
                "No candidate matches what the speaker indicated.";
            criteria["ambiguous"] =
                "More than one candidate could match and the message does not distinguish them.";
            return criteria;
        }

        // 判定AIの選択をホワイトリスト検証する。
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

        internal static string KindLabel(string kind) => kind switch {
            "followCommand" => "Person",
            "groupCommand" => "Group",
            "attachCommand" or "detachCommand" => "Item",
            "teleportCommand" => "Place",
            _ => "Candidate"
        };

        // 確認要約 (人間向け)。候補名はサニタイズ済み正式名で、
        // 部分一致で確定した場合も相手が却下できる。
        internal static (string Ja, string En) Summary(
                string kind, Candidate candidate) => kind switch {
            "followCommand" => (
                candidate.Name + "の後を追いかける",
                "following " + candidate.Name),
            "groupCommand" => (
                "グループ変更先: " + candidate.Name,
                "switching the group to " + candidate.Name),
            "attachCommand" => (
                "装着: " + candidate.Name,
                "attaching " + candidate.Name),
            "detachCommand" => (
                "解除: " + candidate.Name,
                "detaching " + candidate.Name),
            // 場所は表示名だけ。リージョン名・座標は出さない。
            "teleportCommand" => (
                "テレポート先: " + candidate.Name,
                "teleporting to " + candidate.Name),
            _ => (candidate.Name, candidate.Name)
        };

        internal static string Diagnostic(string kind, MatchResult match,
                string result, string reason) =>
            "intent: param-candidates kind=" + kind
            + " status=" + match.Status
            + " candidates=" + match.Candidates.Count
            + " exact=" + match.ExactCount
            + " partial=" + match.PartialCount
            + " scanned=" + match.Scanned
            + " result=" + result + " reason=" + reason;
    }
}
