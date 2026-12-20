using System;
using System.Collections.Generic;
using System.Linq;

namespace SecondBot.Client {
    // ランダム発言で流す記事1件 (RSSのタイトルとリンク)。
    class RandomSpeechItem {
        public string Title { get; }
        public string Link { get; }
        public RandomSpeechItem(string title, string link) {
            Title = title;
            Link = link;
        }
    }

    // ランダム発言の重複回避と「静かなときだけ」の判定。
    // 流した記事のリンクを覚えておき、まだ流していない記事から
    // 選ぶ。全部流し終えていたら、一番前に流した記事を再び選ぶ
    // (ホットエントリーは入れ替わるので、再起動なしでも同じ記事
    // ばかりにならない)。覚えるのは直近100件までで、それより
    // 古いものは忘れる。プロセス内だけの記憶で、再起動したら
    // リセットされる。
    class RandomSpeechPicker {
        const int Capacity = 100;
        readonly object gate = new object();
        readonly Random random;
        // 流した順のリンク。先頭が一番古い。
        readonly Queue<string> postedOrder = new Queue<string>();
        readonly HashSet<string> posted = new HashSet<string>();

        public RandomSpeechPicker() : this(new Random()) {
        }

        // テスト用に乱数を差し替えられる。
        public RandomSpeechPicker(Random random) {
            this.random = random;
        }

        // 覚えている件数 (診断ログ用)。
        public int PostedCount {
            get { lock (gate) { return posted.Count; } }
        }

        // 記事一覧から1件選んで、流したものとして覚える。
        // タイトルかリンクが空の記事は選ばない。選べる記事が
        // なければnull。
        public RandomSpeechItem? Pick(IReadOnlyList<RandomSpeechItem> items) {
            lock (gate) {
                var candidates = items
                    .Where(i => !string.IsNullOrWhiteSpace(i.Title)
                        && !string.IsNullOrWhiteSpace(i.Link))
                    .GroupBy(i => i.Link)
                    .Select(g => g.First())
                    .ToList();
                if (candidates.Count == 0) return null;
                var unseen = candidates
                    .Where(i => !posted.Contains(i.Link))
                    .ToList();
                RandomSpeechItem picked;
                if (unseen.Count > 0) {
                    picked = unseen[random.Next(unseen.Count)];
                } else {
                    // 全部流し済み: 一番前に流したものを選ぶ。
                    var order = postedOrder.ToList();
                    picked = candidates
                        .OrderBy(i => order.IndexOf(i.Link))
                        .First();
                }
                Remember(picked.Link);
                return picked;
            }
        }

        void Remember(string link) {
            if (posted.Contains(link)) {
                // 再び流した分は新しいものとして数え直す。
                var kept = postedOrder.Where(l => l != link).ToList();
                postedOrder.Clear();
                foreach (string l in kept) postedOrder.Enqueue(l);
            } else {
                posted.Add(link);
            }
            postedOrder.Enqueue(link);
            while (postedOrder.Count > Capacity) {
                posted.Remove(postedOrder.Dequeue());
            }
        }

        // 周りの公開チャットが silence 以上途切れていたら静か。
        // まだ誰も喋っていない (MinValue) ときも静かとみなす。
        public static bool IsQuiet(DateTime now, DateTime lastPublicChat,
                TimeSpan silence) {
            return now - lastPublicChat >= silence;
        }
    }
}
