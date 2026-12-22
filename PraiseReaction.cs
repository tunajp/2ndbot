namespace SecondBot.Client {
    // 褒められたら喜ぶアニメーション (issue #123) の判定。
    // 公開チャットでは名前を呼ばれたときだけ、IMでは常に「自分宛て」とみなす。
    // 他の人同士の会話で出た「すごい」に跳びつかないための線引き。
    // 連投で跳び続けないよう、発動したら60秒は次を出さない。
    public class PraiseReaction {
        public static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(60);

        private static readonly string[] PraiseWords = {
            "すごい", "凄い", "えらい", "偉い", "かわいい", "可愛い",
            "さすが", "流石", "すてき", "素敵", "いい子", "よくできた",
            "よくやった", "上手", "うまい", "かっこいい", "格好いい",
            "すばらしい", "素晴らしい", "最高", "天才", "おりこう", "お利口",
            "great", "awesome", "amazing", "wonderful", "cute",
            "good job", "well done",
        };

        // 否定形は褒め言葉に数えない (「すごくない」等)。
        private static readonly string[] Negations = {
            "すごくない", "凄くない", "えらくない", "偉くない",
            "かわいくない", "可愛くない", "さすがじゃない", "流石じゃない",
            "すてきじゃない", "素敵じゃない", "いい子じゃない",
            "上手じゃない", "うまくない", "かっこよくない", "格好よくない",
            "すばらしくない", "素晴らしくない", "最高じゃない",
            "天才じゃない", "おりこうじゃない", "お利口じゃない",
            "not great", "not cute", "not amazing",
        };

        private DateTime lastReactedAt = DateTime.MinValue;

        // 「すごーい」「すっごい」「かわいー」等の伸ばし・促音を吸収する。
        internal static string Normalize(string message) {
            string normalized = message.ToLowerInvariant()
                .Replace("ー", "").Replace("っ", "")
                .Replace("〜", "").Replace("~", "")
                .Replace(" ", "").Replace("　", "");
            // 「かわいー」(→かわい) と「かわいい」を同じ形に寄せる。
            while (normalized.Contains("いい")) {
                normalized = normalized.Replace("いい", "い");
            }
            return normalized;
        }

        // 褒め言葉が入っていれば、その言葉を返す。無ければ null。
        public static string? FindPraise(string? message) {
            if (string.IsNullOrWhiteSpace(message)) return null;
            string normalized = Normalize(message);
            // 否定形の部分だけ取り除いてから探す
            // (「すごくないけどかわいい」の後半は褒め言葉として拾う)。
            foreach (string negation in Negations) {
                normalized = normalized.Replace(Normalize(negation), "");
            }
            foreach (string word in PraiseWords) {
                if (normalized.Contains(Normalize(word))) return word;
            }
            return null;
        }

        // 発動してよければ褒め言葉を返し、クールダウンを開始する。
        // addressed: 公開チャットで名前を呼ばれた、またはIMであること。
        // blocked: 座っている・踊っている・おとなしくモード等、邪魔をしたくない状態。
        public string? TryReact(string? message, bool addressed, bool blocked, DateTime now) {
            if (!addressed || blocked) return null;
            if (now - this.lastReactedAt < Cooldown) return null;
            string? word = FindPraise(message);
            if (word == null) return null;
            this.lastReactedAt = now;
            return word;
        }
    }
}
