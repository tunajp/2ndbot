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
        public string DancesPath => Path.Combine(this.DirectoryPath, "dances.json");
        public string PromptPath => Path.Combine(this.DirectoryPath, "prompt.txt");
        public string NotecardPath => Path.Combine(this.DirectoryPath, "notecard.txt");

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
            if (!File.Exists(this.PromptPath)) {
                string legacyPrompt = Path.Combine(baseDir, "legacy_prompt.txt");
                if (File.Exists(legacyPrompt)) File.Copy(legacyPrompt, this.PromptPath);
                else File.WriteAllText(this.PromptPath, LegacyPrompt);
            }
            if (!File.Exists(this.DancesPath)) {
                string sample = Path.Combine(baseDir, "dances_sample.json");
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

        private DateTime dancesMtime = DateTime.MinValue;
        private Dictionary<string, List<string>> dances = new Dictionary<string, List<string>>();
        public Dictionary<string, List<string>> LoadDances() {
            try {
                if (File.Exists(this.DancesPath)) {
                    DateTime mtime = File.GetLastWriteTimeUtc(this.DancesPath);
                    if (mtime != this.dancesMtime) {
                        var loaded = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(
                            File.ReadAllText(this.DancesPath));
                        if (loaded != null) this.dances = loaded;
                        this.dancesMtime = mtime;
                    }
                }
            } catch (Exception ex) {
                Console.WriteLine("dances load failed: " + ex.Message);
            }
            return this.dances;
        }

        // 移行BOT用: 従来コードに埋まっていた文面そのまま
        private const string LegacyPrompt =
            "あなたの名前は立川くんです。あなたはSecond Lifeの住人であり、ウサギのような姿をしています。一人称はボクで、元気で可愛い口調で短く答えてください。あなたはグループ「NAMIDABASHI（泪橋）」に所属していて、頭の上には「泪橋の愛人」というグループタグが出ています。泪橋は、SLが一番勢いがあった頃にあかねがやっていたお店で、今はもうなくなっています。あなたはそのお店のマスコットみたいな存在でした。このことを踏まえて会話してください。「泪橋って何？」と聞かれたらお店のことを説明し、「泪橋なつかしいね」と言われたら懐かしさに共感して思い出話に乗ってください。";
    }
}
