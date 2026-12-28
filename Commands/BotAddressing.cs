namespace SecondBot.Client {
    // 発言先頭の呼び名を剥がす共通処理。
    // 実地事例 (2026-12-28): 呼び名一覧が「立川」だけの環境で
    // 「立川君立って」と言われると、名前剥がし後に「君立って」が
    // 残り、他者宛て除外パターン「君に?(立って|降りて)」に当たって
    // 立つ意図が漏れた。呼び名直後の敬称 (君/くん/さん/ちゃん/様)
    // も呼びかけの一部として一緒に剥がす。
    // 「みんな立って」「○○さん立って」のような他者宛ては、呼び名
    // 自体が先頭に無いのでここでは剥がれず、除外判定がそのまま効く。
    internal static class BotAddressing {
        private static readonly string[] honorifics = {
            "ちゃん", "くん", "君", "さん", "様"
        };

        // 先頭の呼び名 (+直後の敬称) を剥がした残りを返す。
        // 呼び名が先頭に無ければ元の文字列 (前後空白のみ除去) を返す。
        internal static string StripLeadingName(string? message,
                IEnumerable<string> botNames) {
            string text = (message ?? "").Trim();
            foreach (string name in botNames
                    .Where(n => !string.IsNullOrWhiteSpace(n))
                    .OrderByDescending(n => n.Length)) {
                if (!text.StartsWith(name, StringComparison.OrdinalIgnoreCase))
                    continue;
                int rest = name.Length;
                // 英数字の呼び名がより長い英単語の一部なら呼びかけではない。
                if (rest < text.Length
                        && char.IsAsciiLetterOrDigit(name[^1])
                        && char.IsAsciiLetterOrDigit(text[rest]))
                    continue;
                // 呼び名直後の敬称も剥がす (「立川」+「君立って」対策)。
                // 呼び名自体が敬称込み (「立川君」) の場合は最長一致で
                // 先に剥がれているので二重には剥がれない。
                foreach (string honorific in honorifics) {
                    if (text.AsSpan(rest).StartsWith(honorific,
                            StringComparison.Ordinal)) {
                        rest += honorific.Length;
                        break;
                    }
                }
                return text.Substring(rest)
                    .TrimStart(' ', '　', ',', '、', ':', '：');
            }
            return text;
        }
    }
}
