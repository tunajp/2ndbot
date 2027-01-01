namespace SecondBot.Client {
    // 抑制ログの連打を抑える共通ゲート (issue #216)。
    //
    // 返信抑制 (レートリミット) は混雑時ほど頻繁に起き、起きるたびに
    // 1行ずつログへ出すとジャーナルが埋まってしまう (2026-12-31夜、
    // 昼の混雑時に rate limit ログ286件)。壊れた設定ファイルの
    // 再読み込みで同じ問題を直した ConfigReloadGate (issue #195) と
    // 同じ型で、理由区分と相手の組ごとに:
    // - 初回は即出す
    // - その後は一定間隔 (既定60秒) が空くか、抑制件数が一定数
    //   (既定50件) たまった時点で、抑制した件数つきで要約として出す
    //
    // 相手別に分けるのは、混雑の正体が「大勢から少しずつ」なのか
    // 「1人の連投」なのかを後から追えるようにするため (2026-12-31昼の
    // 286件は、イベントの発表役1人への抑制が約86%だった)。相手の
    // 識別子は平文の名前・UUIDではなく、runtime-state の返信
    // ストリーク等と同じ salt 付きハッシュ (RuntimeStateStore.HashKey)
    // を呼び出し側が渡す。ハッシュは runtime-state.json の
    // ReplyStreaks の KeyHash と一致するので、会話ログ・IMログに
    // 残る相手のUUIDから同じハッシュを計算すれば照合できる。
    //
    // ゲートが決めるのはログの頻度だけで、抑制挙動そのものは
    // 呼び出し側の従来どおり。ログに出すのは件数・理由区分・
    // ハッシュ化した相手キーのみで、名前・UUIDは含めない。
    public class SuppressionLogGate {
        public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(60);
        public const int DefaultCountThreshold = 50;

        private class KeyState {
            public DateTime LastLoggedAt;
            public int Suppressed;
            public bool HasLogged;
        }

        private readonly Dictionary<string, KeyState> states = new();
        private readonly object gate = new();
        private readonly TimeSpan interval;
        private readonly int countThreshold;

        public SuppressionLogGate()
            : this(DefaultInterval, DefaultCountThreshold) { }

        internal SuppressionLogGate(TimeSpan interval, int countThreshold) {
            this.interval = interval;
            this.countThreshold = Math.Max(1, countThreshold);
        }

        // 相手なし (ボイス等の全体に対する抑制) の従来形。
        public bool ShouldLog(string key, DateTime now, out int suppressed) =>
            this.ShouldLog(key, "", now, out suppressed);

        // この抑制をログへ出してよければ true。相手は salt 付き
        // ハッシュ化済みのキーで渡すこと (平文の名前・UUIDは渡さない)。
        // 前回ログ以降に抑制して出さなかった件数は suppressed に返す
        // (要約用)。件数は理由区分×相手ごとに数える。
        public bool ShouldLog(string key, string partnerHash,
                DateTime now, out int suppressed) {
            string composite = key + "\n" + (partnerHash ?? "");
            lock (this.gate) {
                if (!this.states.TryGetValue(composite, out var state)) {
                    state = new KeyState();
                    this.states[composite] = state;
                }
                if (!state.HasLogged) {
                    state.HasLogged = true;
                    state.LastLoggedAt = now;
                    state.Suppressed = 0;
                    suppressed = 0;
                    return true;
                }
                if (now - state.LastLoggedAt >= this.interval
                        || state.Suppressed >= this.countThreshold) {
                    suppressed = state.Suppressed;
                    state.Suppressed = 0;
                    state.LastLoggedAt = now;
                    return true;
                }
                state.Suppressed++;
                suppressed = 0;
                return false;
            }
        }

        internal int SuppressedCount(string key) =>
            this.SuppressedCount(key, "");

        internal int SuppressedCount(string key, string partnerHash) {
            lock (this.gate) {
                return this.states.TryGetValue(
                    key + "\n" + (partnerHash ?? ""), out var state)
                    ? state.Suppressed : 0;
            }
        }
    }
}
