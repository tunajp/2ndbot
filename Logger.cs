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
            if (username.Contains("..")) {
                Console.WriteLine("error...contains \"..\"");
                Environment.Exit(0);
            }
            this.userDirectory = username;
            string logDir = logDirectory ?? Constants.LOGDIR;
            this.mkdir(logDir);
            this.userDirectory = logDir + Path.DirectorySeparatorChar + this.userDirectory + Path.DirectorySeparatorChar;
            this.mkdir(this.userDirectory);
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
                    RotateIfNeeded(filename);
                    using (StreamWriter writer = new StreamWriter(filename, true)) {
                        writer.WriteLine(line);
                    }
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
            Console.WriteLine("log rotated: " + filename);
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
            this.AppendLine(this.userDirectory + from + ".txt",
                DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss") + ":" + message);
        }
    }
}