using System.Text.RegularExpressions;

namespace SecondBot.Client {
    // タグ漏れの受け皿。LLMが「座るね」と返答しながら意図タグを
    // 出さなかった実地事例 (2026-12-27) への対策で、タグが無い
    // 場合だけ、決定的パターンで座る系意図へ倒す。
    // 呼び出し側は指名・IMなど宛先が成立した発言に限ること
    // (周囲の他人同士の会話を拾わないため)。
    // 倒した先でも権限表・クールダウン・L2確認・候補選択という
    // 従来の検証をすべて通る。ここは入口の補完にすぎない。
    internal static class SitIntentFallback {
        internal sealed record Result(string? Kind, string Reason);

        private static readonly Regex sitExpression = new(
            @"座って|座ろう|座ら|座れない|座れる|座ってほしい|座ってくれ|座ってください|座りなさい|座ってみて"
            + @"|\bsit\b|\btake a seat\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex positionOrSeat = new(
            @"隣|横|右隣|左隣|右の|左の|その|あの|あれ|これ|そこ|椅子|ソファ|ベンチ|スツール|席"
            + @"|\bchair\b|\bsofa\b|\bbench\b|\bstool\b|\bnext to me\b|\bbeside me\b|\bon my (right|left)\b|\bthat (chair|sofa|bench|seat)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex restExpression = new(
            @"休もう|休憩|疲れ|一緒に座ろう|座ろうか|\brest\b|\bsit down with me\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        // 否定・過去・引用・仮定・他者への誘いは拾わない。
        private static readonly Regex excluded = new(
            @"座らない|座らなく|座るな|座っちゃだめ|座ってはだめ|座らないで|座らんで"
            + @"|座った|座ってた|座っていた|座ってくれた"
            + @"|もし|だったら座|たら座って|「|『"
            + @"|(さん|ちゃん|くん|君|彼|彼女|みんな|あなた|あんた)に?座って"
            + @"|\b(don't|do not|never) sit\b|\bsat\b|\bif\b[^.]*\bsit\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // 戻り値 Kind が null で Reason が "none" 以外なら、
        // 座る系らしいのに倒せなかった (診断ログ用)。
        internal static Result Classify(string message, IReadOnlyList<string> botNames) {
            string text = (message ?? "").Trim();
            foreach (string name in botNames.Where(n => !string.IsNullOrWhiteSpace(n))
                    .OrderByDescending(n => n.Length)) {
                if (!text.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
                if (text.Length > name.Length && char.IsAsciiLetterOrDigit(name[^1])
                        && char.IsAsciiLetterOrDigit(text[name.Length])) continue;
                text = text.Substring(name.Length).TrimStart(' ', '　', ',', '、', ':', '：');
                break;
            }
            if (!sitExpression.IsMatch(text)) return new Result(null, "none");
            if (excluded.IsMatch(text)) return new Result(null, "excluded");
            // 位置・席の指定があれば候補選択のある sitCommand へ。
            // 「ボクの横の椅子」「右隣の椅子に座れない？」等。
            if (positionOrSeat.IsMatch(text)) return new Result("sitCommand", "position-sit");
            if (restExpression.IsMatch(text)) return new Result("rest", "rest-sit");
            return new Result("sit_chair", "plain-sit");
        }

        // 座る表現は無いが席・方向の言葉だけある発言か
        // (「右の椅子がいいな」)。一般発言では実行せず、診断ログ
        // reason=no-sit-expression の材料にだけ使う。明確化待ち中の
        // 答えとして拾うのは SitClarification 側。
        internal static bool HasSeatOrDirection(string message) {
            string text = (message ?? "").Trim();
            return text.Length is > 0 and <= 40
                && !sitExpression.IsMatch(text)
                && !excluded.IsMatch(text)
                && positionOrSeat.IsMatch(text);
        }
    }
}
