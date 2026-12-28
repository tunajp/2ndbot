namespace SecondBot.Client {
    // 長い文をチャット/IMで一度に送れる長さに分割する (issue #180)。
    // Second Lifeのチャット/IMには1回で送れる長さの上限があり、
    // 超えた分は相手に届かない可能性がある。900文字を超える文は
    // 文末・改行・空白の切れ目を優先して割り、順番に送る。
    // URLのような長い単語は、切れ目が見つかる限り途中で割らない。
    public static class ChatMessageSplitter {
        public const int MaxChunkLength = 900;

        private const string SentenceEnders = "。！？.!?…";
        private const string ClosingMarks = "」』）)】〉》\"'";

        public static IReadOnlyList<string> Split(string? message,
                int maxLength = MaxChunkLength) {
            if (string.IsNullOrEmpty(message) || maxLength <= 0
                    || message.Length <= maxLength)
                return new[] { message ?? string.Empty };

            var chunks = new List<string>();
            string rest = message;
            while (rest.Length > maxLength) {
                int cut = FindCut(rest, maxLength);
                string chunk = rest.Substring(0, cut).TrimEnd();
                if (chunk.Length > 0) chunks.Add(chunk);
                rest = rest.Substring(cut).TrimStart(' ', '\t', '\r', '\n', '　');
                if (rest.Length == 0) break;
            }
            if (rest.Length > 0) chunks.Add(rest);
            return chunks.Count > 0 ? chunks : new[] { message };
        }

        // 先頭 maxLength 文字の中で割る位置 (切れ目の直後) を返す。
        // 後半 (maxLength/2 以降) に文末・改行・空白があればそこを
        // 優先し、なければ上限で割る。サロゲートペアは壊さない。
        private static int FindCut(string text, int maxLength) {
            int floor = maxLength / 2;

            // 文末: 句読点の直後 (閉じ括弧等が続く場合はそれも含める)。
            // 英字の .!? はURLや小数の中にも出るため、後ろに空白や
            // 閉じ括弧があるときだけ文末とみなす。
            for (int i = maxLength - 1; i >= floor; i--) {
                if (SentenceEnders.IndexOf(text[i]) < 0) continue;
                if ((text[i] == '.' || text[i] == '!' || text[i] == '?')
                        && i + 1 < text.Length
                        && !char.IsWhiteSpace(text[i + 1])
                        && ClosingMarks.IndexOf(text[i + 1]) < 0)
                    continue;
                int cut = i + 1;
                while (cut < maxLength && ClosingMarks.IndexOf(text[cut]) >= 0)
                    cut++;
                return cut;
            }
            // 改行・空白・読点
            for (int i = maxLength - 1; i >= floor; i--) {
                char c = text[i];
                if (c == '\n' || c == '\r' || c == ' ' || c == '\t'
                        || c == '　' || c == '、' || c == '，' || c == ',')
                    return i + 1;
            }
            // 切れ目なし: 上限で割る (絵文字等の途中にならないよう調整)
            int hard = maxLength;
            if (hard > 1 && char.IsHighSurrogate(text[hard - 1])) hard--;
            return hard;
        }
    }
}
