using System.Text.Json;

namespace SecondBot.Client {
    // BOTごとのデータフォルダ。複数BOTを同時運用しても
    // 記憶・ログ・巡回・友達リスト・ダンス・プロンプトが混ざらないようにする。
    // 旧配置 (実行ファイル直下) からの移行はコピーのみで、元は消さない。
    public class BotData {
        public string DirectoryPath { get; }
        public string BotName { get; }
        public bool MigratedLegacy { get; private set; }

        public string LogDirectory => Path.Combine(this.DirectoryPath, "log");
        public string MemoryDirectory => Path.Combine(this.DirectoryPath, "memory");
        public string FriendsPath => Path.Combine(this.DirectoryPath, "friends.json");
        public string PatrolPath => Path.Combine(this.DirectoryPath, "patrol.json");
        public string GesturesPath => Path.Combine(this.DirectoryPath, "gestures.json");
        public string RandomSpeechPath => Path.Combine(this.DirectoryPath, "random-speech.json");
        public string SecurityPath => Path.Combine(this.DirectoryPath, "security.json");
        public string SocialPath => Path.Combine(this.DirectoryPath, "social.json");
        public string GreetPath => Path.Combine(this.DirectoryPath, "greet.json");
        public string EventCrowdPath => Path.Combine(this.DirectoryPath, "event-crowd.json");
        public string ProfilePath => Path.Combine(this.DirectoryPath, "profile.json");
        public string WalkmapPath => Path.Combine(this.DirectoryPath, "walkmap.json");
        public string DancesPath => Path.Combine(this.DirectoryPath, "dances.json");
        public string PromptPath => Path.Combine(this.DirectoryPath, "prompt.txt");
        public string ExamplesPath => Path.Combine(this.DirectoryPath, "examples.txt");
        public string NotecardPath => Path.Combine(this.DirectoryPath, "notecard.txt");
        public string NotecardEnPath => Path.Combine(this.DirectoryPath, "notecard.en.txt");

        public BotData(string firstname, string lastname, string? dataDir) {
            this.BotName = firstname + "_" + lastname;
            string baseDir = AppContext.BaseDirectory;
            this.DirectoryPath = string.IsNullOrWhiteSpace(dataDir)
                ? Path.Combine(baseDir, "bots", this.BotName)
                : (Path.IsPathRooted(dataDir) ? dataDir : Path.Combine(baseDir, dataDir));
            Directory.CreateDirectory(this.DirectoryPath);
            Directory.CreateDirectory(this.LogDirectory);
            Directory.CreateDirectory(this.MemoryDirectory);
            this.Migrate(baseDir);
            this.LogInventory();
        }

        // データバージョンを見て、必要なマイグレーションを順に適用する。
        // 各手順は冪等にし、終わるたびにバージョンを記録する。
        // 失敗したらそこで止め、次回起動時に続きから再試行する。
        private void Migrate(string baseDir) {
            int current = this.ReadDataVersion();
            if (current > AppVersion.DataVersion) {
                // データの方が新しい (古いアプリで起動した) 場合は触らない
                Console.WriteLine("bot data: data version " + current
                    + " is newer than app data version " + AppVersion.DataVersion
                    + " for " + this.BotName + ", skipping migration");
                return;
            }
            var steps = new (int From, int To, Action<string> Run)[] {
                (0, 1, this.MigrateLegacy),
                // 次の大型アップデートではここに (1, 2, ...) を追加する
            };
            foreach (var step in steps) {
                if (current != step.From) continue;
                try {
                    step.Run(baseDir);
                    current = step.To;
                    this.WriteDataVersion(current);
                    Console.WriteLine("bot data: migrated " + this.BotName
                        + " data version " + step.From + " -> " + step.To);
                } catch (Exception ex) {
                    Console.WriteLine("bot data: migration " + step.From + " -> " + step.To
                        + " failed for " + this.BotName + ": " + ex.GetType().Name);
                    return;
                }
            }
            if (current < AppVersion.DataVersion) {
                // 新規BOT (旧データなし) は現行版として開始する
                this.WriteDataVersion(AppVersion.DataVersion);
            }
        }

        private string DataVersionPath => Path.Combine(this.DirectoryPath, "data-version.txt");
        private int ReadDataVersion() {
            try {
                if (File.Exists(this.DataVersionPath)) {
                    if (int.TryParse(File.ReadAllText(this.DataVersionPath).Trim(), out int v)
                            && v >= 0) return v;
                    // 壊れた版ファイルで旧データ移行を再実行したり
                    // 上書きしたりしない。現行版として触らず警告だけ出す
                    // (issue #195)。
                    Console.WriteLine("bot data: WARNING data-version.txt is corrupt for "
                        + this.BotName + ", skipping migration");
                    return AppVersion.DataVersion;
                }
                // 旧マーカーがある場合は移行済み (版1) として扱う
                if (File.Exists(Path.Combine(this.DirectoryPath, ".migrated-legacy"))) return 1;
            } catch (Exception ex) {
                Console.WriteLine("bot data: WARNING data-version.txt unreadable for "
                    + this.BotName + ": " + ex.GetType().Name);
                return AppVersion.DataVersion;
            }
            return 0;
        }
        private void WriteDataVersion(int version) {
            try {
                // tmpへ書いてMoveする原子的書き込み (途中終了で壊れない)。
                string tmp = this.DataVersionPath + ".tmp";
                File.WriteAllText(tmp, version.ToString());
                File.Move(tmp, this.DataVersionPath, true);
            } catch (Exception ex) {
                Console.WriteLine("bot data: failed to write data version for "
                    + this.BotName + ": " + ex.GetType().Name);
            }
        }
        public int CurrentDataVersion => this.ReadDataVersion();

        // 版0→1: 旧配置のデータをコピーする。旧ログ log/<BOT名>/ があるBOTだけが対象で、
        // 別BOTが他人のデータを引き継がない。元は削除しない。
        // コピーはこのBOTに必要な範囲だけに絞る (issue #200)。
        // memory/ と log/ の丸ごとコピーは、他BOTのログや一時ファイル・
        // 退避ファイルまで引き継いでしまうためしない。
        private void MigrateLegacy(string baseDir) {
            int copied = MigrateLegacyFiles(baseDir, this.BotName, this.DirectoryPath);
            if (copied < 0) return;
            File.WriteAllText(Path.Combine(this.DirectoryPath, ".migrated-legacy"), DateTime.UtcNow.ToString("o") + " copied=" + copied);
            this.MigratedLegacy = true;
            Console.WriteLine("bot data: migrated legacy data for " + this.BotName
                + " (copied " + copied + " files, originals kept)");
        }

        // 旧配置からこのBOTの分だけをコピーし、件数を返す。
        // 対象でなければ -1。テストからも呼べるよう静的に切り出す。
        internal static int MigrateLegacyFiles(string baseDir, string botName,
                string directoryPath) {
            string legacyLog = Path.Combine(baseDir, "log", botName);
            if (!Directory.Exists(legacyLog)) return -1;
            if (string.Equals(Path.GetFullPath(directoryPath),
                    Path.GetFullPath(baseDir), StringComparison.OrdinalIgnoreCase)) return -1;
            string logDirectory = Path.Combine(directoryPath, "log");
            string memoryDirectory = Path.Combine(directoryPath, "memory");
            Directory.CreateDirectory(logDirectory);
            Directory.CreateDirectory(memoryDirectory);
            int copied = 0;
            foreach (string name in new[] { "friends.json", "patrol.json", "notecard.txt" }) {
                string src = Path.Combine(baseDir, name);
                string dst = Path.Combine(directoryPath, name);
                if (File.Exists(src) && !File.Exists(dst)
                        && CopyFileAtomic(src, dst)) copied++;
            }
            copied += CopyLegacyMemory(Path.Combine(baseDir, "memory"), memoryDirectory);
            // 自BOTの会話・IMログだけ。diary と stats.json は旧配置では
            // 共有されていたが、このBOTのものとして引き継ぐ。
            // disk.json / memory.json は毎回上書きする出力なので不要。
            copied += CopyLegacyLog(legacyLog, Path.Combine(logDirectory, botName));
            copied += CopyLegacyDiary(Path.Combine(baseDir, "log", "diary"),
                Path.Combine(logDirectory, "diary"));
            string legacyStats = Path.Combine(baseDir, "log", "stats.json");
            string statsDst = Path.Combine(logDirectory, "stats.json");
            if (File.Exists(legacyStats) && !File.Exists(statsDst)
                    && CopyFileAtomic(legacyStats, statsDst)) {
                copied++;
            }
            // 旧来の挙動を変えないよう、プロンプトとダンスは旧文面で生成する
            string dancesPath = Path.Combine(directoryPath, "dances.json");
            if (!File.Exists(dancesPath)) {
                string sample = Path.Combine(baseDir, "samples", "dances_sample.json");
                if (File.Exists(sample)) CopyFileAtomic(sample, dancesPath);
            }
            return copied;
        }

        // 旧 memory/ から引き継ぐのは、既知の状態ファイルと
        // UUID名の会話記憶だけ。一時ファイル (.tmp) や壊れたファイルの
        // 退避 (.corrupt-*)、未知のファイルはコピーしない (issue #200)。
        private static readonly HashSet<string> LegacyMemoryFiles = new HashSet<string> {
            "names.json", "birthdays.json", "timezones.json",
            "shared.json", "messages.json", "blacklists.json",
            "greet-history.json", "social-state.json", "api-usage.json",
            "runtime-state.json", "runtime-state.salt",
        };

        private static int CopyLegacyMemory(string src, string dst) {
            if (!Directory.Exists(src) || IsSymlinkDirectory(src)) return 0;
            int copied = 0;
            Directory.CreateDirectory(dst);
            foreach (string file in Directory.GetFiles(src)) {
                string name = Path.GetFileName(file);
                bool known = LegacyMemoryFiles.Contains(name)
                    || (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                        && Guid.TryParse(Path.GetFileNameWithoutExtension(name), out _));
                if (!known) continue;
                string target = Path.Combine(dst, name);
                if (!File.Exists(target) && CopyFileAtomic(file, target)) copied++;
            }
            return copied;
        }

        // tmpへコピーして長さを照合してからMoveする。途中終了で
        // 半端なファイルが宛先に残らない。シンボリックリンクは辿らない。
        internal static bool CopyFileAtomic(string src, string dst) {
            var srcInfo = new FileInfo(src);
            if (!srcInfo.Exists || srcInfo.LinkTarget != null) return false;
            string tmp = dst + ".tmp-migrate";
            if (File.Exists(tmp)) File.Delete(tmp);
            File.Copy(src, tmp);
            if (new FileInfo(tmp).Length != srcInfo.Length) {
                try { File.Delete(tmp); } catch { }
                throw new IOException("migration copy length mismatch");
            }
            File.Move(tmp, dst);
            if (new FileInfo(dst).Length != srcInfo.Length)
                throw new IOException("migration copy length mismatch");
            return true;
        }

        private static bool IsSymlinkDirectory(string path) =>
            new DirectoryInfo(path).LinkTarget != null;

        // 旧ログは既知範囲だけ引き継ぐ: log.txt / chat.txt (ローテーション
        // 含む) と IMログ (*.txt)。一時ファイル・退避・未知拡張子・
        // サブフォルダ・シンボリックリンクはコピーしない (issue #200)。
        private static int CopyLegacyLog(string src, string dst) {
            if (!Directory.Exists(src) || IsSymlinkDirectory(src)) return 0;
            int copied = 0;
            Directory.CreateDirectory(dst);
            foreach (string file in Directory.GetFiles(src)) {
                string name = Path.GetFileName(file);
                bool known = name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".txt.1", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".txt.2", StringComparison.OrdinalIgnoreCase)
                    || name.EndsWith(".txt.3", StringComparison.OrdinalIgnoreCase);
                if (!known || name.Contains(".corrupt-")) continue;
                string target = Path.Combine(dst, name);
                if (!File.Exists(target) && CopyFileAtomic(file, target))
                    copied++;
            }
            return copied;
        }

        // 日誌は日付名のMarkdownだけ。
        private static int CopyLegacyDiary(string src, string dst) {
            if (!Directory.Exists(src) || IsSymlinkDirectory(src)) return 0;
            int copied = 0;
            Directory.CreateDirectory(dst);
            foreach (string file in Directory.GetFiles(src)) {
                string name = Path.GetFileName(file);
                if (!System.Text.RegularExpressions.Regex.IsMatch(name,
                        @"^\d{4}-\d{2}-\d{2}\.md$")) continue;
                string target = Path.Combine(dst, name);
                if (!File.Exists(target) && CopyFileAtomic(file, target))
                    copied++;
            }
            return copied;
        }

        // 起動時にBOTフォルダの中身の有無と記憶件数をログへ残す。
        // デプロイで bots/ を引き継ぎ忘れると新規フォルダとして静かに
        // 作り直されてしまう (2026-12-23の事故) ため、件数が見える形にする。
        // ファイル名一覧やUUIDは出さず、既知の設定ファイルの有無と件数だけ。
        private void LogInventory() {
            try {
                int memoryFiles = Directory.GetFiles(this.MemoryDirectory).Length;
                string Present(string path) => File.Exists(path) ? "yes" : "no";
                Console.WriteLine("bot data: inventory for " + this.BotName
                    + " memoryFiles=" + memoryFiles
                    + " patrol=" + Present(this.PatrolPath)
                    + " friends=" + Present(this.FriendsPath)
                    + " security=" + Present(this.SecurityPath)
                    + " prompt=" + Present(this.PromptPath)
                    + " examples=" + Present(this.ExamplesPath)
                    + " gestures=" + Present(this.GesturesPath)
                    + " profile=" + Present(this.ProfilePath)
                    + " dances=" + Present(this.DancesPath)
                    + " notecard=" + Present(this.NotecardPath));
                if (memoryFiles == 0 && !File.Exists(this.PatrolPath)
                        && !File.Exists(this.FriendsPath) && !File.Exists(this.PromptPath)) {
                    Console.WriteLine("bot data: WARNING " + this.BotName
                        + " folder looks empty/new (no memory, patrol, friends or prompt);"
                        + " if this is not a first run, check that bots/ was carried over on deploy");
                }
            } catch (Exception ex) {
                Console.WriteLine("bot data: inventory failed for " + this.BotName + ": " + ex.GetType().Name);
            }
        }

        // prompt.txt / examples.txt は会話のたびに呼ばれるため、
        // mtimeキャッシュ＋失敗ゲートで再読と例外ログ連打を防ぐ
        // (issue #195)。読めない間は前の正常な文面を保持し、
        // 消えた・空になったら汎用文面へ戻す。
        private readonly ConfigReloadGate promptReloadGate = new ConfigReloadGate();
        private string? cachedPrompt;
        private readonly ConfigReloadGate examplesReloadGate = new ConfigReloadGate();
        private List<(string Role, string Text)>? cachedExamples;

        private string? LoadPromptText() {
            DateTime mtime = DateTime.MinValue;
            long size = -1;
            try {
                var stat = ConfigReloadGate.Stat(this.PromptPath);
                if (stat == null) {
                    this.cachedPrompt = null;
                    this.promptReloadGate.Reset();
                    return null;
                }
                (mtime, size) = stat.Value;
                if (this.promptReloadGate.ShouldAttempt(mtime, size, DateTime.UtcNow)) {
                    string text = File.ReadAllText(this.PromptPath).Trim();
                    this.cachedPrompt = text.Length > 0 ? text : null;
                    this.promptReloadGate.Succeeded(mtime, size);
                }
            } catch (Exception ex) {
                if (this.promptReloadGate.Failed(mtime, size, DateTime.UtcNow))
                    Console.WriteLine("prompt load failed: " + ex.GetType().Name);
            }
            return this.cachedPrompt;
        }

        // prompt.txt があればそれ、無ければ汎用プロンプト
        public string LoadPrompt(string displayName, string firstPerson = "ボク") {
            string? text = this.LoadPromptText();
            if (text != null)
                return text.Replace("{name}", displayName).Replace("{first_person}", firstPerson);
            return "あなたの名前は" + displayName + "です。あなたはSecond Lifeの住人です。"
                + "一人称は" + firstPerson + "で、元気で可愛い口調で短く答えてください。";
        }

        private List<(string Role, string Text)>? LoadExamplesRaw() {
            DateTime mtime = DateTime.MinValue;
            long size = -1;
            try {
                var stat = ConfigReloadGate.Stat(this.ExamplesPath);
                if (stat == null) {
                    this.cachedExamples = null;
                    this.examplesReloadGate.Reset();
                    return null;
                }
                (mtime, size) = stat.Value;
                if (this.examplesReloadGate.ShouldAttempt(mtime, size, DateTime.UtcNow)) {
                    var parsed = new List<(string, string)>();
                    foreach (string line in File.ReadAllLines(this.ExamplesPath)) {
                        int idx = line.IndexOf(':');
                        if (idx <= 0) continue;
                        string role = line.Substring(0, idx).Trim();
                        string text = line.Substring(idx + 1).Trim();
                        if ((role == "user" || role == "assistant") && text.Length > 0)
                            parsed.Add((role, text));
                    }
                    this.cachedExamples = parsed.Count > 0 ? parsed : null;
                    this.examplesReloadGate.Succeeded(mtime, size);
                }
            } catch (Exception ex) {
                if (this.examplesReloadGate.Failed(mtime, size, DateTime.UtcNow))
                    Console.WriteLine("examples load failed: " + ex.GetType().Name);
            }
            return this.cachedExamples;
        }

        // 会話の見本 (few-shot)。examples.txt があればそれを使い、
        // 無ければ汎用の見本を使う。1行1発言で "user: ..." / "assistant: ..." 形式。
        // {name} {first_person} {call_name} {call_name_raw} が置換される。
        public List<(string Role, string Text)> LoadExamples(
                string displayName, string firstPerson, string callName, string callNameRaw) {
            var raw = this.LoadExamplesRaw();
            if (raw != null) {
                return raw.Select(e => (e.Role, e.Text
                    .Replace("{name}", displayName)
                    .Replace("{first_person}", firstPerson)
                    .Replace("{call_name_raw}", callNameRaw)
                    .Replace("{call_name}", callName))).ToList();
            }
            var result = new List<(string, string)>();
            result.Add(("user", "あなたの名前はなんですか？"));
            result.Add(("assistant", firstPerson + "の名前は" + displayName + "だよ！"));
            result.Add(("user", "私の名前は" + callNameRaw + "です。"));
            result.Add(("assistant", "よろしくね。" + callName + "！"));
            result.Add(("user", displayName + "は普段何をしているの？"));
            result.Add(("assistant", firstPerson + "はSecond Lifeで友達とおしゃべりしたり、世界を探検したりしているよ。"));
            result.Add(("user", "おはよう！"));
            result.Add(("assistant", "おはよう！今日もいい日だね。"));
            return result;
        }

        internal const int MaxDanceMilliseconds = 10 * 60 * 1000;
        private readonly ConfigReloadGate dancesReloadGate = new ConfigReloadGate();
        private Dictionary<string, List<string>> dances = new Dictionary<string, List<string>>();

        // dances.json は曲名がキーになる形式なので、説明用の
        // _comment で始まるキーはダンスとして読み込まない
        // (値が文字列でも全体の読み込みを失敗させない)。
        internal static Dictionary<string, List<string>> ParseDances(string json) {
            var result = new Dictionary<string, List<string>>();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("dances.json root is not an object");
            foreach (var prop in doc.RootElement.EnumerateObject()) {
                if (prop.Name.StartsWith("_comment")) continue;
                if (prop.Value.ValueKind != JsonValueKind.Array) continue;
                var values = new List<string>();
                foreach (var item in prop.Value.EnumerateArray())
                    values.Add(item.ValueKind == JsonValueKind.String
                        ? item.GetString() ?? "" : item.ToString());
                // 要素不足・時間非数値の項目は再生時に例外になるため捨てる。
                // 時間には上限を付け、異常値で何時間も踊り続けない (issue #200)。
                if (values.Count >= 3
                        && int.TryParse(values[2], out int danceMs)
                        && danceMs >= 0 && danceMs <= MaxDanceMilliseconds)
                    result[prop.Name] = values;
            }
            return result;
        }

        public Dictionary<string, List<string>> LoadDances() {
            DateTime mtime = DateTime.MinValue;
            long size = -1;
            try {
                var stat = ConfigReloadGate.Stat(this.DancesPath);
                if (stat == null) {
                    this.dances = new Dictionary<string, List<string>>();
                    this.dancesReloadGate.Reset();
                } else {
                    (mtime, size) = stat.Value;
                    if (this.dancesReloadGate.ShouldAttempt(mtime, size, DateTime.UtcNow)) {
                        this.dances = ParseDances(File.ReadAllText(this.DancesPath));
                        this.dancesReloadGate.Succeeded(mtime, size);
                        Console.WriteLine("dances: config loaded count="
                            + this.dances.Count);
                    }
                }
            } catch (Exception ex) {
                if (this.dancesReloadGate.Failed(mtime, size, DateTime.UtcNow))
                    Console.WriteLine("dances load failed: " + ex.GetType().Name);
            }
            return this.dances;
        }

    }
}
