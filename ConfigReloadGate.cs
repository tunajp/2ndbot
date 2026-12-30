namespace SecondBot.Client {
    // 設定ファイルのmtime再読み込みの共通ゲート (issue #195)。
    //
    // 従来は読み込みに失敗すると成功済みmtimeを更新しないストアが多く、
    // 呼ばれるたび (会話判定や発言のたび) に同じ壊れたファイルを再読・
    // 再解析して例外ログを連打していた。逆に失敗時にmtimeを先に記録する
    // ストアでは、書き込み途中の失敗でファイルが変わるまで復旧しなかった。
    //
    // このゲートは失敗したmtimeを覚え、同じmtimeでは初回5秒後・以降60秒
    // 間隔まで再試行しない。例外ログは最初の1回と、10回連続失敗
    // (約10分) ごとの再警告だけ出すよう、Failed が戻り値で知らせる。
    // mtimeが変われば即再試行するので、運用者が直せばすぐ反映される。
    // 失敗時の挙動 (前の設定保持・安全側既定・失敗時オフ) は各ストア側の
    // 従来どおりで、ゲートは再試行の間隔とログ頻度だけを決める。
    public class ConfigReloadGate {
        private readonly object gate = new object();
        private DateTime loadedMtime = DateTime.MinValue;
        private DateTime failedMtime = DateTime.MinValue;
        private DateTime nextRetryAt = DateTime.MinValue;
        private int consecutiveFailures = 0;

        // このmtimeのファイルを読むべきか。成功済みと同じmtimeなら読まない。
        // 失敗したmtimeと同じ間は再試行時刻まで読まない。
        public bool ShouldAttempt(DateTime mtime, DateTime now) {
            lock (this.gate) {
                if (mtime == this.loadedMtime) return false;
                if (mtime == this.failedMtime && now < this.nextRetryAt) return false;
                return true;
            }
        }

        public void Succeeded(DateTime mtime) {
            lock (this.gate) {
                this.loadedMtime = mtime;
                this.failedMtime = DateTime.MinValue;
                this.nextRetryAt = DateTime.MinValue;
                this.consecutiveFailures = 0;
            }
        }

        // 読み込み失敗を記録し、例外ログを出してよければ true を返す。
        // 初回は書き込み途中の一時失敗を拾うため5秒後に再試行し、
        // 以降は60秒間隔。ログは初回と10回連続失敗ごとだけ。
        public bool Failed(DateTime mtime, DateTime now) {
            lock (this.gate) {
                if (mtime != this.failedMtime) {
                    this.failedMtime = mtime;
                    this.consecutiveFailures = 0;
                }
                this.consecutiveFailures++;
                this.nextRetryAt = now.AddSeconds(
                    this.consecutiveFailures == 1 ? 5 : 60);
                return this.consecutiveFailures == 1
                    || this.consecutiveFailures % 10 == 0;
            }
        }

        // ファイルが消えたとき用。再び現れたら同じmtimeでも即読む。
        public void Reset() {
            lock (this.gate) {
                this.loadedMtime = DateTime.MinValue;
                this.failedMtime = DateTime.MinValue;
                this.nextRetryAt = DateTime.MinValue;
                this.consecutiveFailures = 0;
            }
        }

        internal int ConsecutiveFailures {
            get { lock (this.gate) return this.consecutiveFailures; }
        }
    }
}
