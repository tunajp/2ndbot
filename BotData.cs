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
                        + " failed for " + this.BotName + ": " + ex.Message);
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
                if (File.Exists(this.DataVersionPath)
                    && int.TryParse(File.ReadAllText(this.DataVersionPath).Trim(), out int v)) return v;
                // 旧マーカーがある場合は移行済み (版1) として扱う
                if (File.Exists(Path.Combine(this.DirectoryPath, ".migrated-legacy"))) return 1;
            } catch { }
            return 0;
        }
        private void WriteDataVersion(int version) {
            File.WriteAllText(this.DataVersionPath, version.ToString());
        }
        public int CurrentDataVersion => this.ReadDataVersion();

        // 版0→1: 旧配置のデータをコピーする。旧ログ log/<BOT名>/ があるBOTだけが対象で、
        // 別BOTが他人のデータを引き継がない。元は削除しない。
        private void MigrateLegacy(string baseDir) {
            string legacyLog = Path.Combine(baseDir, "log", this.BotName);
            if (!Directory.Exists(legacyLog)) return;
            if (string.Equals(Path.GetFullPath(this.DirectoryPath),
                    Path.GetFullPath(baseDir), StringComparison.OrdinalIgnoreCase)) return;
            int copied = 0;
            foreach (string name in new[] { "friends.json", "patrol.json", "notecard.txt" }) {
                string src = Path.Combine(baseDir, name);
                string dst = Path.Combine(this.DirectoryPath, name);
                if (File.Exists(src) && !File.Exists(dst)) { File.Copy(src, dst); copied++; }
            }
            copied += CopyDirectory(Path.Combine(baseDir, "memory"), this.MemoryDirectory);
            copied += CopyDirectory(Path.Combine(baseDir, "log"), this.LogDirectory);
            // 旧来の挙動を変えないよう、プロンプトとダンスは旧文面で生成する
            if (!File.Exists(this.DancesPath)) {
                string sample = Path.Combine(baseDir, "samples", "dances_sample.json");
                if (File.Exists(sample)) File.Copy(sample, this.DancesPath);
            }
            File.WriteAllText(Path.Combine(this.DirectoryPath, ".migrated-legacy"), DateTime.UtcNow.ToString("o") + " copied=" + copied);
            this.MigratedLegacy = true;
            Console.WriteLine("bot data: migrated legacy data for " + this.BotName
                + " (copied " + copied + " files, originals kept)");
        }

        private static int CopyDirectory(string src, string dst) {
            if (!Directory.Exists(src)) return 0;
            int copied = 0;
            Directory.CreateDirectory(dst);
            foreach (string file in Directory.GetFiles(src)) {
                string target = Path.Combine(dst, Path.GetFileName(file));
                if (!File.Exists(target)) { File.Copy(file, target); copied++; }
            }
            foreach (string dir in Directory.GetDirectories(src)) {
                copied += CopyDirectory(dir, Path.Combine(dst, Path.GetFileName(dir)));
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
                    + " dances=" + Present(this.DancesPath)
                    + " notecard=" + Present(this.NotecardPath));
                if (memoryFiles == 0 && !File.Exists(this.PatrolPath)
                        && !File.Exists(this.FriendsPath) && !File.Exists(this.PromptPath)) {
                    Console.WriteLine("bot data: WARNING " + this.BotName
                        + " folder looks empty/new (no memory, patrol, friends or prompt);"
                        + " if this is not a first run, check that bots/ was carried over on deploy");
                }
            } catch (Exception ex) {
                Console.WriteLine("bot data: inventory failed for " + this.BotName + ": " + ex.Message);
            }
        }

        // prompt.txt があればそれ、無ければ汎用プロンプト
        public string LoadPrompt(string displayName, string firstPerson = "ボク") {
            try {
                if (File.Exists(this.PromptPath)) {
                    string text = File.ReadAllText(this.PromptPath).Trim();
                    if (text.Length > 0) return text.Replace("{name}", displayName).Replace("{first_person}", firstPerson);
                }
            } catch (Exception ex) {
                Console.WriteLine("prompt load failed: " + ex.Message);
            }
            return "あなたの名前は" + displayName + "です。あなたはSecond Lifeの住人です。"
                + "一人称は" + firstPerson + "で、元気で可愛い口調で短く答えてください。";
        }

        // 会話の見本 (few-shot)。examples.txt があればそれを使い、
        // 無ければ汎用の見本を使う。1行1発言で "user: ..." / "assistant: ..." 形式。
        // {name} {first_person} {call_name} {call_name_raw} が置換される。
        public List<(string Role, string Text)> LoadExamples(
                string displayName, string firstPerson, string callName, string callNameRaw) {
            var result = new List<(string, string)>();
            try {
                if (File.Exists(this.ExamplesPath)) {
                    foreach (string line in File.ReadAllLines(this.ExamplesPath)) {
                        int idx = line.IndexOf(':');
                        if (idx <= 0) continue;
                        string role = line.Substring(0, idx).Trim();
                        string text = line.Substring(idx + 1).Trim()
                            .Replace("{name}", displayName)
                            .Replace("{first_person}", firstPerson)
                            .Replace("{call_name_raw}", callNameRaw)
                            .Replace("{call_name}", callName);
                        if ((role == "user" || role == "assistant") && text.Length > 0)
                            result.Add((role, text));
                    }
                    if (result.Count > 0) return result;
                }
            } catch (Exception ex) {
                Console.WriteLine("examples load failed: " + ex.Message);
            }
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

        private DateTime dancesMtime = DateTime.MinValue;
        private Dictionary<string, List<string>> dances = new Dictionary<string, List<string>>();

        // dances.json は曲名がキーになる形式なので、説明用の
        // _comment で始まるキーはダンスとして読み込まない
        // (値が文字列でも全体の読み込みを失敗させない)。
        internal static Dictionary<string, List<string>> ParseDances(string json) {
            var result = new Dictionary<string, List<string>>();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return result;
            foreach (var prop in doc.RootElement.EnumerateObject()) {
                if (prop.Name.StartsWith("_comment")) continue;
                if (prop.Value.ValueKind != JsonValueKind.Array) continue;
                var values = new List<string>();
                foreach (var item in prop.Value.EnumerateArray())
                    values.Add(item.ValueKind == JsonValueKind.String
                        ? item.GetString() ?? "" : item.ToString());
                result[prop.Name] = values;
            }
            return result;
        }

        public Dictionary<string, List<string>> LoadDances() {
            try {
                if (File.Exists(this.DancesPath)) {
                    DateTime mtime = File.GetLastWriteTimeUtc(this.DancesPath);
                    if (mtime != this.dancesMtime) {
                        this.dances = ParseDances(File.ReadAllText(this.DancesPath));
                        this.dancesMtime = mtime;
                    }
                }
            } catch (Exception ex) {
                Console.WriteLine("dances load failed: " + ex.Message);
            }
            return this.dances;
        }

    }
}
