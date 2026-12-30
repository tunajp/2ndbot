using System.Security.Cryptography;

namespace SecondBot.Client {

    public class Program {

        public static int myAppCount = 0;
        public static List<MyApplication> apps = new List<MyApplication>();

        // 設定ファイルの監視でBOTを動的に追加・削除・更新するための状態。
        private static readonly object settingsLock = new object();
        private static Dictionary<string, (BotConfig Config, MyApplication App)> running =
            new Dictionary<string, (BotConfig, MyApplication)>();
        private static string lastSettingsHash = "";
        private static System.Timers.Timer? reloadTimer;
        // ローカル変数だとGCに回収されて監視が止まるため静的に保持する。
        private static FileSystemWatcher? settingsWatcher;

        static void Main(string[] args) {
            if (args.Contains("--setup")) { SetupWizard.Run(); return; }
            if (args.Contains("--version")) { Console.WriteLine("2ndbot " + AppVersion.Version); return; }
            if (!File.Exists(Constants.SETTING_XML_FILENAME)) {
                Console.WriteLine(".settings.xml がありません。./2ndbot --setup で作れます。");
                return;
            }
            Console.WriteLine("2ndBot Start (version " + AppVersion.Version + ")");

            Console.CancelKeyPress += Console_CancelKeyPress;

            try {
                string text = ReadSettingsText();
                List<BotConfig> configs = BotSettings.Parse(text);
                Console.WriteLine("Bots:" + configs.Count);
                lock (settingsLock) {
                    foreach (BotConfig config in configs) {
                        try {
                            StartBot(config);
                        } catch (Exception e) {
                            // 1体の起動失敗で全員落とさない (issue #195)
                            Console.WriteLine("settings: failed to start "
                                + config.DisplayName + ": " + e.GetType().Name);
                        }
                    }
                }
                if (running.Count == 0) {
                    Console.WriteLine("settings: no bot could be started");
                    Environment.Exit(1);
                }
                lastSettingsHash = Hash(text);
            } catch (Exception e) {
                Console.WriteLine("settings: " + e.GetType().Name);
                Environment.Exit(1);
            }

            WatchSettings();

            // 一旦終了させない
            using (ManualResetEvent manualResetEvent = new ManualResetEvent(false))
            {
                manualResetEvent.WaitOne();
            }
        }

        private static MyApplication StartBot(BotConfig config) {
            Console.WriteLine(config.DisplayName + " " + config.NicknameList[0] + " ...starting");
            // コンストラクタの中でログインが始まるため、カウンタは先に
            // 増やす。後だとログイン失敗が先に届いたときにカウンタが
            // 負になり、終了判定をすり抜けて不在のまま残る (issue #149)。
            myAppCount += 1;
            MyApplication app;
            try {
                app = new MyApplication(
                    config.Firstname, config.Lastname, config.Password, config.Start,
                    config.NicknameList, config.Home, config.Bed,
                    config.OpenaiApikey, config.GeminiApikey, config.GeminiModel,
                    config.OpenaiModel, config.Script, config.ActiveGroup,
                    config.Owner, config.DataDir, config.FirstPerson, config.Language, config.IntentMode, config.OwnerUuid);
            } catch {
                myAppCount -= 1;
                throw;
            }
            running[config.Key] = (config, app);
            apps.Add(app);
            return app;
        }

        private static void StopBot(BotConfig config) {
            if (!running.TryGetValue(config.Key, out var entry)) return;
            running.Remove(config.Key);
            apps.Remove(entry.App);
            myAppCount -= 1;
            Console.WriteLine(config.DisplayName + " ...stopping (settings changed)");
            try {
                entry.App.StopForSettingsChange();
            } catch (Exception ex) {
                Console.WriteLine("settings: stop failed: " + ex.GetType().Name);
            }
        }

        // .settings.xml の変更を監視し、再起動なしでBOTの追加・削除・
        // 更新を反映する。編集途中の壊れた内容では現状維持する。
        // 再読み込みを遅延実行する。タイマーは1つだけ持ち、作り直す
        // ときは旧タイマーを破棄する (issue #200)。
        private static void ScheduleReload(int delayMilliseconds) {
            lock (settingsLock) {
                reloadTimer?.Stop();
                reloadTimer?.Dispose();
                reloadTimer = new System.Timers.Timer(delayMilliseconds)
                    { AutoReset = false };
                reloadTimer.Elapsed += (_, _) => ReloadSettings();
                reloadTimer.Start();
            }
        }

        private static void WatchSettings() {
            try {
                string fullPath = Path.GetFullPath(Constants.SETTING_XML_FILENAME);
                string dir = Path.GetDirectoryName(fullPath) ?? ".";
                var watcher = new FileSystemWatcher(dir, Path.GetFileName(fullPath));
                watcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size
                    | NotifyFilters.FileName | NotifyFilters.CreationTime;
                FileSystemEventHandler onChanged = (_, _) =>
                    ScheduleReload(2000);
                watcher.Changed += onChanged;
                watcher.Created += onChanged;
                watcher.Deleted += onChanged;
                watcher.Renamed += (_, _) => onChanged(null, null!);
                watcher.Error += (_, e) => {
                    // 監視が止まったら作り直して読み直す。Errorハンドラ
                    // 自体の例外で監視が死んだままにならないよう全体を守る。
                    try {
                        Console.WriteLine("settings: watcher error: "
                            + e.GetException().GetType().Name
                            + ", restarting watcher");
                        try { watcher.Dispose(); } catch { }
                        if (ReferenceEquals(settingsWatcher, watcher))
                            settingsWatcher = null;
                        WatchSettings();
                    } catch (Exception ex) {
                        Console.WriteLine("settings: watcher restart failed: "
                            + ex.GetType().Name + ", retrying in 60s");
                        ScheduleWatcherRetry();
                    }
                };
                settingsWatcher?.Dispose();
                settingsWatcher = watcher;
                watcher.EnableRaisingEvents = true;
                Console.WriteLine("settings: watching " + Constants.SETTING_XML_FILENAME
                    + " (botの追加・削除・更新は再起動なしで反映されます)");
                // 監視開始直後に1回読み直す (起動〜監視開始の間の変更や、
                // Error再起動直後の変更を取りこぼさないため)。
                ScheduleReload(2000);
            } catch (Exception ex) {
                Console.WriteLine("settings: watcher start failed: "
                    + ex.GetType().Name + ", retrying in 60s");
                ScheduleWatcherRetry();
            }
        }

        private static System.Timers.Timer? watcherRetryTimer;
        private static void ScheduleWatcherRetry() {
            lock (settingsLock) {
                watcherRetryTimer?.Stop();
                watcherRetryTimer?.Dispose();
                watcherRetryTimer = new System.Timers.Timer(60000)
                    { AutoReset = false };
                watcherRetryTimer.Elapsed += (_, _) => WatchSettings();
                watcherRetryTimer.Start();
            }
        }

        private static void ReloadSettings() {
            lock (settingsLock) {
                string text;
                try {
                    text = ReadSettingsText();
                } catch (Exception ex) {
                    Console.WriteLine("settings: 読み取れないため現状維持します: "
                        + ex.GetType().Name + " (60秒後に再試行)");
                    // lock保持中なのでタイマーだけ仕掛けて抜ける
                    Task.Run(() => ScheduleReload(60000));
                    return;
                }
                string hash = Hash(text);
                if (hash == lastSettingsHash) return;
                List<BotConfig> configs;
                try {
                    configs = BotSettings.Parse(text);
                } catch (Exception ex) {
                    // 編集途中の壊れたXMLで全員落とさない。
                    Console.WriteLine("settings: 内容が不正なため現状維持します: "
                        + ex.GetType().Name);
                    return;
                }
                var oldConfigs = running.Values.Select(v => v.Config).ToList();
                SettingsDiff diff = BotSettings.Diff(oldConfigs, configs);
                bool applied = true;
                foreach (BotConfig removed in diff.Removed) StopBot(removed);
                foreach (BotConfig changed in diff.Changed) {
                    // どの項目が変わったかはログに出さない。
                    Console.WriteLine("settings: " + changed.DisplayName + " の設定が変わったため再起動します");
                    StopBot(changed);
                    try {
                        StartBot(changed);
                    } catch (Exception ex) {
                        applied = false;
                        Console.WriteLine("settings: failed to restart "
                            + changed.DisplayName + ": " + ex.GetType().Name);
                    }
                }
                foreach (BotConfig added in diff.Added) {
                    Console.WriteLine("settings: " + added.DisplayName + " を追加します");
                    try {
                        StartBot(added);
                    } catch (Exception ex) {
                        applied = false;
                        Console.WriteLine("settings: failed to start "
                            + added.DisplayName + ": " + ex.GetType().Name);
                    }
                }
                if (diff.Removed.Count + diff.Changed.Count + diff.Added.Count == 0) {
                    Console.WriteLine("settings: 変更はありませんでした");
                }
                if (applied) {
                    lastSettingsHash = hash;
                } else {
                    // 適用できなかった分は60秒後に再試行する。
                    // ハッシュを更新しないので同じ内容でも拾い直せる。
                    Task.Run(() => ScheduleReload(60000));
                }
            }
        }

        // 編集ソフトがロックしている間は少し待って再試行する。
        private static string ReadSettingsText() {
            for (int attempt = 0; ; attempt++) {
                try {
                    using var stream = new FileStream(
                        Constants.SETTING_XML_FILENAME, FileMode.Open,
                        FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream);
                    return reader.ReadToEnd();
                } catch (IOException) when (attempt < 5) {
                    Thread.Sleep(500);
                }
            }
        }

        private static string Hash(string text) =>
            Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

        static void Console_CancelKeyPress(Object? sender, ConsoleCancelEventArgs e) {
            Console.WriteLine("Ctrl+C");
            foreach(var app in apps.ToList()) {
                try {
                    app.exitApp();
                } catch (Exception ex) {
                    Console.WriteLine("exit failed: " + ex.GetType().Name);
                }
            }
            e.Cancel = true;
        }
    }
}
