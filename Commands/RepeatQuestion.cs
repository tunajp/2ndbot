using System.Text;

namespace SecondBot.Client {

    // 同じ質問の繰り返し検知 (issue #121)。
    // 同じ相手の直近の発言に今の発言とほぼ同じものがあれば、返答の
    // 言い回しを変えるようシステム指示へ固定文を足すための判定。
    //
    // セキュリティの前提 (設計時にGeminiのレビューを受けた):
    // - ユーザーの発言や前回の回答そのものはシステム指示へ引用しない。
    // 検知結果 (真偽・何往復前か・類似度) だけを固定文と診断ログに
    // 反映するので、プロンプトインジェクションの面は増えない。
    // - 固有名詞だけ違う短い質問や、否定の有無が違う発言は似て見えても
    // 別物として扱う (閾値を高くし、否定の有無が違えば類似とみなさない)。
    public static class RepeatQuestion {
        // 直近何往復まで見るか
        public const int LookbackTurns = 10;
        // 正規化後これ未満は相づち・挨拶として対象外
        public const int MinNormalizedLength = 6;
        // 文字bigram類似度 (Dice係数) の閾値
        public const double SimilarityThreshold = 0.85;

        private static readonly string[] NegationMarkers = {
            "ない", "くない", "ません", "なかった", "やめて", "キャンセル", "拒否",
        };

        // 検知結果。TurnsAgo は1が直前の往復。Similarity は0〜1。
        public readonly record struct Match(int TurnsAgo, double Similarity);

        // history は古い順の相手の発言だけ。今の発言とほぼ同じものが
        // 直近 LookbackTurns 往復以内にあれば、最も新しいものを返す。
        public static Match? Find(IReadOnlyList<string> history, string message) {
            string current = Normalize(message);
            if (current.Length < MinNormalizedLength) return null;
            int start = Math.Max(0, history.Count - LookbackTurns);
            for (int i = history.Count - 1; i >= start; i--) {
                string past = Normalize(history[i]);
                if (past.Length < MinNormalizedLength) continue;
                double similarity = Similarity(current, past);
                if (similarity >= SimilarityThreshold) {
                    return new Match(history.Count - i, similarity);
                }
            }
            return null;
        }

        // 言い回しを変えるための固定のシステム指示。発言内容は含めない。
        public static string Instruction() {
            return "\n相手は直近で似た質問を繰り返しています。直近の類似した質問に対する回答と表現が重複しないよう、"
            + "結論や重要な条件・前回提示した手順や選択肢は変えずに、導入や説明の構成・言い回しを変えて答えてください。"
            + "前回の文面をそのまま繰り返さないでください。ただし、変えるために必要な情報を省略したり、"
            + "不自然に短くしたりしないでください。";
        }

        public static double Similarity(string a, string b) {
            if (a == b) return 1.0;
            // 否定の有無が違う発言は、似て見えても意味が逆なので別物。
            if (HasNegation(a) != HasNegation(b)) return 0.0;
            var gramsA = Bigrams(a);
            var gramsB = new Dictionary<string, int>();
            foreach (string gram in Bigrams(b)) gramsB[gram] = gramsB.TryGetValue(gram, out int n) ? n + 1 : 1;
            int totalB = gramsB.Values.Sum();
            if (gramsA.Count == 0 || gramsB.Count == 0) return 0.0;
            int common = 0;
            foreach (var gram in gramsA) {
                if (gramsB.TryGetValue(gram, out int count) && count > 0) {
                    common++;
                    gramsB[gram] = count - 1;
                }
            }
            return 2.0 * common / (gramsA.Count + totalB);
        }

        private static bool HasNegation(string text) {
            foreach (string marker in NegationMarkers) {
                if (text.Contains(marker)) return true;
            }
            return false;
        }

        private static List<string> Bigrams(string text) {
            var grams = new List<string>();
            for (int i = 0; i + 1 < text.Length; i++) {
                grams.Add(text.Substring(i, 2));
            }
            return grams;
        }

        // 表記ゆれを吸収する: 全角半角統一・小文字化のうえ、空白・句読点・
        // 疑問符・長音・繰り返し記号などを落とす。
        public static string Normalize(string? text) {
            if (string.IsNullOrEmpty(text)) return "";
            string normalized = text.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
            var sb = new StringBuilder(normalized.Length);
            foreach (char c in normalized) {
                if (char.IsWhiteSpace(c)) continue;
                if ("、。,.・…‥！!？?「」『』()（）[]~〜ー―-_=+*＊#＃@＠:：;；/／\\|｜'\"’”`".Contains(c)) continue;
                sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
