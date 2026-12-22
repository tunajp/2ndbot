namespace SecondBot.Client {
    // ボット同士の無限会話でAPI枠を食い潰さないための歯止め (issue #138)。
    //
    // - 同じ相手への返信間隔に下限を設ける (既定10秒、security.json の
    //   replyIntervalSeconds で変更可、0で無効)。間隔内の連投は最後の1件だけに
    //   遅らせて返す (呼び出し側で古い保留をキャンセルする)。
    // - 相手がこちらの返信直後に即レスする往復が続くと、間隔を倍々に伸ばす
    //   (上限5分)。人間が考えて返す普通の会話 (返信から30秒以上空く) では
    //   伸びず、むしろ1段ずつ戻る。10分空けばリセット。
    // - 1日あたりの会話返信API呼び出しに上限を設ける (既定400回、
    //   security.json の dailyApiLimit で変更可、0で無効)。JST日付でリセット。
    //   数えるのは返信生成の呼び出し1回分 (skip判定を含む)。モデル
    //   フォールバックの再試行や記憶要約の内部呼び出しは数えない。
    public class ReplyRateLimiter {
        public const int DefaultIntervalSeconds = 10;
        public const int DefaultDailyApiLimit = 400;
        public const int MaxIntervalSeconds = 300;
        private const int ResetAfterSeconds = 600;

        private class PartnerState {
            public DateTime LastReplyAt;
            public int Streak;
        }

        private readonly Dictionary<string, PartnerState> partners = new();
        private readonly object gate = new();
        private DateOnly dailyDate;
        private int dailyCount;

        public readonly record struct Plan(
            bool DailyLimitReached, TimeSpan Delay, int Streak, TimeSpan Interval);

        private static DateOnly JstDate(DateTime nowUtc) =>
            DateOnly.FromDateTime(nowUtc.AddHours(9));

        private void RollDaily(DateTime nowUtc) {
            var today = JstDate(nowUtc);
            if (today != this.dailyDate) {
                this.dailyDate = today;
                this.dailyCount = 0;
            }
        }

        // 現在の間隔 (秒)。往復が続くほど倍々、上限あり。
        internal static int IntervalSeconds(int baseSeconds, int streak) {
            if (baseSeconds <= 0) return 0;
            long interval = (long)baseSeconds << Math.Min(streak, 10);
            return (int)Math.Min(interval, MaxIntervalSeconds);
        }

        // 返信してよいか・どれだけ待つかを決める。記録は Commit で行う
        // (連投の最後の1件だけが実際に返信されるため)。
        public Plan MakePlan(string key, DateTime nowUtc,
                int baseIntervalSeconds, int dailyApiLimit) {
            lock (this.gate) {
                this.RollDaily(nowUtc);
                if (dailyApiLimit > 0 && this.dailyCount >= dailyApiLimit) {
                    return new Plan(true, TimeSpan.Zero, 0, TimeSpan.Zero);
                }
                if (baseIntervalSeconds <= 0
                        || !this.partners.TryGetValue(key, out var state)) {
                    return new Plan(false, TimeSpan.Zero, 0,
                        TimeSpan.FromSeconds(Math.Max(0, baseIntervalSeconds)));
                }
                double gap = (nowUtc - state.LastReplyAt).TotalSeconds;
                int streak = gap >= ResetAfterSeconds ? 0 : state.Streak;
                int interval = IntervalSeconds(baseIntervalSeconds, streak);
                double delay = Math.Max(0, interval - gap);
                return new Plan(false, TimeSpan.FromSeconds(delay), streak,
                    TimeSpan.FromSeconds(interval));
            }
        }

        // 実際に返信する (APIを呼ぶ) 時点で記録する。
        // incomingAt は相手の発言時刻。こちらの前回返信直後の即レスなら
        // 往復ストリークを伸ばし、間が空いていれば1段戻す。
        // 日次上限に達していたら false (返信しない)。
        public bool Commit(string key, DateTime nowUtc, DateTime incomingAt,
                int baseIntervalSeconds, int dailyApiLimit) {
            lock (this.gate) {
                this.RollDaily(nowUtc);
                if (dailyApiLimit > 0 && this.dailyCount >= dailyApiLimit) {
                    return false;
                }
                this.dailyCount++;
                if (!this.partners.TryGetValue(key, out var state)) {
                    state = new PartnerState { LastReplyAt = nowUtc, Streak = 0 };
                    this.partners[key] = state;
                    return true;
                }
                double gap = (nowUtc - state.LastReplyAt).TotalSeconds;
                double incomingGap = (incomingAt - state.LastReplyAt).TotalSeconds;
                int rapidWindow = Math.Max(30, baseIntervalSeconds * 3);
                if (gap >= ResetAfterSeconds) state.Streak = 0;
                else if (incomingGap <= rapidWindow) state.Streak++;
                else state.Streak = Math.Max(0, state.Streak - 1);
                state.LastReplyAt = nowUtc;
                if (this.partners.Count > 256) {
                    var stale = this.partners
                        .Where(kv => (nowUtc - kv.Value.LastReplyAt).TotalSeconds
                            >= ResetAfterSeconds)
                        .Select(kv => kv.Key).ToList();
                    foreach (string k in stale) this.partners.Remove(k);
                }
                return true;
            }
        }

        // 日次上限の確認と加算だけ (ボイス返答など間隔制限の対象外用)。
        public bool TryCountDaily(DateTime nowUtc, int dailyApiLimit) {
            lock (this.gate) {
                this.RollDaily(nowUtc);
                if (dailyApiLimit > 0 && this.dailyCount >= dailyApiLimit) {
                    return false;
                }
                this.dailyCount++;
                return true;
            }
        }

        internal int DailyCount(DateTime nowUtc) {
            lock (this.gate) {
                this.RollDaily(nowUtc);
                return this.dailyCount;
            }
        }
    }
}
