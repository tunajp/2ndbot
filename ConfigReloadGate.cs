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
        // キーは文字列。mtime+サイズ、Langのような複数ファイルの署名文字列
        // のどちらでも使える (issue #200)。同mtime・同サイズの編集は
        // 拾えないが、mtimeだけより取りこぼしは狭い。
        private string? loadedKey = null;
        private string? failedKey = null;
        private DateTime nextRetryAt = DateTime.MinValue;
        private int consecutiveFailures = 0;

        // このmtimeのファイルを読むべきか。成功済みと同じmtimeなら読まない。
        // 失敗したmtimeと同じ間は再試行時刻まで読まない。
        public bool ShouldAttempt(DateTime mtime, DateTime now) =>
            this.ShouldAttempt(Key(mtime, -1), now);

        public bool ShouldAttempt(DateTime mtime, long size, DateTime now) =>
            this.ShouldAttempt(Key(mtime, size), now);

        public bool ShouldAttempt(string key, DateTime now) {
            lock (this.gate) {
                if (key == this.loadedKey) return false;
                if (key == this.failedKey && now < this.nextRetryAt) return false;
                return true;
            }
        }

        private static string Key(DateTime mtime, long size) =>
            mtime.Ticks + "|" + size;

        // ファイルのmtime+サイズを1回で取る。無ければ null。
        internal static (DateTime Mtime, long Size)? Stat(string path) {
            var info = new FileInfo(path);
            return info.Exists ? (info.LastWriteTimeUtc, info.Length) : null;
        }

        public void Succeeded(DateTime mtime) => this.Succeeded(Key(mtime, -1));

        public void Succeeded(DateTime mtime, long size) =>
            this.Succeeded(Key(mtime, size));

        public void Succeeded(string key) {
            lock (this.gate) {
                this.loadedKey = key;
                this.failedKey = null;
                this.nextRetryAt = DateTime.MinValue;
                this.consecutiveFailures = 0;
            }
        }

        // 読み込み失敗を記録し、例外ログを出してよければ true を返す。
        // 初回は書き込み途中の一時失敗を拾うため5秒後に再試行し、
        // 以降は60秒間隔。ログは初回と10回連続失敗ごとだけ。
        public bool Failed(DateTime mtime, DateTime now) =>
            this.Failed(Key(mtime, -1), now);

        public bool Failed(DateTime mtime, long size, DateTime now) =>
            this.Failed(Key(mtime, size), now);

        public bool Failed(string key, DateTime now) {
            lock (this.gate) {
                if (key != this.failedKey) {
                    this.failedKey = key;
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
                this.loadedKey = null;
                this.failedKey = null;
                this.nextRetryAt = DateTime.MinValue;
                this.consecutiveFailures = 0;
            }
        }

        // 個別ログの間引き用。ShouldAttempt/Succeeded は使わず、
        // 失敗ログの頻度だけをゲートに任せる (Langの列挙失敗等)。
        // 出してよいときだけ true。成功したら Succeeded でリセットする。
        public bool ShouldLogFailure(string key, DateTime now) =>
            this.Failed(key, now);

        internal int ConsecutiveFailures {
            get { lock (this.gate) return this.consecutiveFailures; }
        }
    }
}
