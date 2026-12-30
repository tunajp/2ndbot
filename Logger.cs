namespace SecondBot.Client {
    public enum Level {
        INFO,
        WARN,
        ERROR,
    }
    public class Logger {
        // ログが育ち続けないよう、5MBを超えたら .1〜.3 の3世代でローテーションする
        const long MAX_LOG_BYTES = 5 * 1024 * 1024;
        const int KEEP_GENERATIONS = 3;
        readonly object logLock = new object();
        string? lastLogError;
        string userDirectory;
        public Logger(string username, string? logDirectory = null) {
            // ".." 等でプロセスを終了させない。フォルダ名として安全な形へ
            // 置き換えて続行する (issue #200)。
            this.userDirectory = SanitizeDirectoryName(username);
            string logDir = logDirectory ?? Constants.LOGDIR;
            this.mkdir(logDir);
            this.userDirectory = logDir + Path.DirectorySeparatorChar + this.userDirectory + Path.DirectorySeparatorChar;
            this.mkdir(this.userDirectory);
        }
        internal static string SanitizeDirectoryName(string? name) {
            string cleaned = (name ?? "").Trim();
            cleaned = cleaned.Replace("..", "__")
                .Replace("/", "_").Replace("\\", "_");
            foreach (char c in Path.GetInvalidFileNameChars())
                cleaned = cleaned.Replace(c, '_');
            if (cleaned.Length == 0 || cleaned == ".") cleaned = "unknown";
            return cleaned;
        }

        void mkdir(string dir) {
            if (!Directory.Exists(dir)) {
                Directory.CreateDirectory(dir);
            }
        }
        public void Info(string message) {
            Level l = Level.INFO;
            this.Logging(l.ToString() + ":" + DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss") + ":" + message);
        }
        public void Warn(string message) {
            Level l = Level.WARN;
            this.Logging(l.ToString() + ":" + DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss") + ":" + message);
        }
        public void Error(string message) {
            Level l = Level.ERROR;
            this.Logging(l.ToString() + ":" + DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss") + ":" + message);
        }
        void AppendLine(string filename, string line) {
            lock (this.logLock) {
                try {
                    // ログフォルダが消されていたら再作成して復旧する。
                    string? directory = Path.GetDirectoryName(filename);
                    if (!string.IsNullOrEmpty(directory))
                        Directory.CreateDirectory(directory);
                    RotateIfNeeded(filename);
                    using (StreamWriter writer = new StreamWriter(filename, true)) {
                        writer.WriteLine(line);
                    }
                    // 成功したらエラー抑制状態をリセットし、次に失敗したら
                    // 改めて1回ログに出るようにする。
                    this.lastLogError = null;
                } catch (Exception e) {
                    // 権限・ディスク満杯で1行ごとにスタックトレースを
                    // 連打しない (issue #195)
                    if (this.lastLogError != e.GetType().Name) {
                        this.lastLogError = e.GetType().Name;
                        Console.WriteLine("log write failed: " + e.GetType().Name);
                    }
                }
            }
        }
        void RotateIfNeeded(string filename) {
            var info = new FileInfo(filename);
            if (!info.Exists || info.Length < MAX_LOG_BYTES) return;
            string oldest = filename + "." + KEEP_GENERATIONS;
            if (File.Exists(oldest)) File.Delete(oldest);
            for (int gen = KEEP_GENERATIONS - 1; gen >= 1; gen--) {
                string src = filename + "." + gen;
                if (File.Exists(src)) File.Move(src, filename + "." + (gen + 1));
            }
            File.Move(filename, filename + ".1");
            Console.WriteLine("log rotated: " + Path.GetFileName(filename));
        }
        void Logging(string message) {
            this.AppendLine(this.userDirectory + Constants.LOGFILE, message);
        }
        public void ChatLog(string message) {
            this.AppendLine(this.userDirectory + Constants.CHATLOGFILE,
                DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss") + ":" + message);
        }
        public void IMLog(string from, string message) {
            if (from.Contains("..")) {
                Console.WriteLine("error...contains \"..\"");
                return;
            }
            this.AppendLine(this.userDirectory
                + SanitizeDirectoryName(from) + ".txt",
                DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss") + ":" + message);
        }
    }
}