using System.Xml.Linq;

namespace SecondBot.Client {
    // 初回セットアップ: 質問に答えるだけで .settings.xml を作る。
    // 使い方: ./2ndbot --setup
    // 最初に言語 (日本語/英語) を選ぶ。既定は日本語。
    public static class SetupWizard {
        // 言語コード ("ja"/"en") の判定。空欄・不明は日本語。
        internal static string NormalizeLanguage(string? input) {
            string s = (input ?? "").Trim().ToLowerInvariant();
            return s is "en" or "english" or "2" ? "en" : "ja";
        }

        // 言語に応じたサンプル一式 (元ファイル名 → BOTフォルダ内の名前)。
        internal static Dictionary<string, string> SampleFiles(string language) {
            string suffix = language == "en" ? ".en" : "";
            return new Dictionary<string, string> {
                { $"samples/friends_sample{suffix}.json", "friends.json" },
                { $"samples/patrol_sample{suffix}.json", "patrol.json" },
                { $"samples/dances_sample{suffix}.json", "dances.json" },
                { $"samples/prompt_sample{suffix}.txt", "prompt.txt" },
                { $"samples/examples_sample{suffix}.txt", "examples.txt" },
                { $"samples/gestures_sample{suffix}.json", "gestures.json" },
                { $"samples/random-speech_sample{suffix}.json", "random-speech.json" },
                { $"samples/security_sample{suffix}.json", "security.json" },
                { $"samples/social_sample{suffix}.json", "social.json" },
                { $"samples/greet_sample{suffix}.json", "greet.json" },
                { $"samples/event-crowd_sample{suffix}.json", "event-crowd.json" },
                { $"samples/profile_sample{suffix}.json", "profile.json" },
                { $"samples/walkmap_sample{suffix}.json", "walkmap.json" },
                { $"samples/notecard_sample{suffix}.txt", "notecard.txt" },
            };
        }

        // 主な呼び名＋ほかの呼び名 (カンマ区切り) を、重複を取り除いて並べる。
        internal static List<string> ParseNicknames(string primary, string? others) {
            var result = new List<string>();
            void Add(string? name) {
                string n = (name ?? "").Trim();
                if (n.Length > 0
                        && !result.Any(r => r.Equals(n, StringComparison.OrdinalIgnoreCase))) {
                    result.Add(n);
                }
            }
            Add(primary);
            foreach (string name in (others ?? "").Split(',', '、')) Add(name);
            return result;
        }

        // firstname/lastname はフォルダ名になるため、パス区切り・..・
        // 制御文字・ファイル名に使えない文字を拒否する (issue #200)。
        internal static bool IsValidBotNamePart(string? value) {
            string name = (value ?? "").Trim();
            if (name.Length == 0 || name == "." || name == "..") return false;
            if (name.Contains("..")) return false;
            foreach (char c in name) {
                if (c == '/' || c == '\\' || char.IsControl(c)) return false;
                if (Path.GetInvalidFileNameChars().Contains(c)) return false;
            }
            return true;
        }

        // 設定を置き換える前の事前チェック。サンプルの有無と宛先の状態を
        // 見て、問題の一覧を返す (空なら問題なし)。
        internal static List<string> Precheck(string language, string baseDir,
                string botDir, string settingsPath) {
            var problems = new List<string>();
            foreach (var pair in SampleFiles(language)) {
                string src = Path.Combine(baseDir, pair.Key);
                if (!File.Exists(src))
                    src = Path.Combine(baseDir, pair.Key.Replace(".en.", "."));
                if (!File.Exists(src))
                    problems.Add("sample missing: " + pair.Key);
                string dest = Path.Combine(botDir, pair.Value);
                if (Directory.Exists(dest))
                    problems.Add("destination is a directory: " + pair.Value);
            }
            if (File.Exists(botDir))
                problems.Add("bot directory path is a file");
            if (Directory.Exists(settingsPath))
                problems.Add("settings path is a directory");
            if (Directory.Exists(settingsPath + ".tmp"))
                problems.Add("settings tmp path is a directory");
            if (Directory.Exists(settingsPath + ".bak"))
                problems.Add("settings backup path is a directory");
            return problems;
        }

        private static void TryRestrictPermissions(string path) {
            if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
            try {
                File.SetUnixFileMode(path,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);
            } catch (Exception ex) {
                // 権限を絞れなかったことを無言にしない (秘密ファイルのため)。
                Console.WriteLine("setup: WARNING could not restrict permissions: "
                    + ex.GetType().Name);
            }
        }

        public static void Run() {
            Console.WriteLine("2ndbot setup / セットアップ");
            string language = NormalizeLanguage(Ask("Language / 言語 (ja=日本語, en=English)", "ja"));
            // 質問文は言語ファイル (lang/<言語>.json) から引く。
            var lang = Lang.Load(language, null);
            string T(string key) => lang.Get("setup." + key);

            Console.WriteLine(T("intro"));
            Console.WriteLine();
            string firstname = Ask(T("firstname"), "");
            // 最近作ったアカウントはlastnameを選ぶ場面がなく "Resident" 扱い。
            // 名前にlastnameが付いていない人は空欄でEnterしてもらう。
            string lastname = Ask(T("lastname"), "Resident");
            string password = AskPassword(T("password"), T("password_hidden"));
            string nickname = Ask(T("nickname"), firstname.ToLower());
            string nicknameOthers = Ask(T("nickname_others"), "");
            var nicknames = ParseNicknames(nickname, nicknameOthers);
            // ownerは発言者名 ("Firstname Lastname") と比較されるので分けて聞く。
            string ownerFirst = Ask(T("owner_firstname"), "");
            string ownerLast = Ask(T("owner_lastname"), "Resident");
            string owner = (ownerFirst + " " + ownerLast).Trim();
            string ownerUuid = Ask(T("owner_uuid"), "");
            string firstPerson = Ask(T("first_person"), T("first_person_default"));
            Console.WriteLine(T("gemini_key_hint"));
            string geminiKey = Ask(T("gemini_key"), "");

            // 必須項目が空のまま書くと起動時に弾かれる設定になるため、
            // 書く前に止める (issue #195)。
            if (firstname.Trim().Length == 0 || lastname.Trim().Length == 0
                    || password.Length == 0 || nicknames.Count == 0
                    || owner.Trim().Length == 0) {
                Console.WriteLine("setup: required fields are empty, nothing was written.");
                return;
            }
            if (ownerUuid.Trim().Length > 0
                    && !LibreMetaverse.UUID.TryParse(ownerUuid.Trim(), out _)) {
                Console.WriteLine("setup: owner_uuid is not a valid UUID, nothing was written.");
                return;
            }
            if (!IsValidBotNamePart(firstname) || !IsValidBotNamePart(lastname)) {
                Console.WriteLine("setup: firstname/lastname contains characters"
                    + " that cannot be used in a folder name, nothing was written.");
                return;
            }
            var bot = new XElement("bot",
                new XElement("firstname", firstname),
                new XElement("lastname", lastname),
                new XElement("password", password),
                nicknames.Select(n => new XElement("nickname", n)),
                new XElement("owner", owner),
                new XElement("first_person", firstPerson),
                new XElement("language", language));
            if (geminiKey.Length > 0) bot.Add(new XElement("gemini_apikey", geminiKey));
            if (ownerUuid.Length > 0) bot.Add(new XElement("owner_uuid", ownerUuid));
            var doc = new XDocument(new XElement("settings", bot));
            // 宛先はすべて実行ファイル位置 (BaseDirectory) 基準に統一する。
            string baseDir = AppContext.BaseDirectory;
            string path = Path.Combine(baseDir, Constants.SETTING_XML_FILENAME);
            string botDir = Path.Combine(baseDir, "bots",
                firstname.Trim() + "_" + lastname.Trim());
            var done = new List<string>();
            // 事前チェックを設定置換前に行い、失敗したら何も置き換えない。
            var problems = Precheck(language, baseDir, botDir, path);
            if (problems.Count > 0) {
                Console.WriteLine("setup: precheck failed, nothing was replaced.");
                foreach (string problem in problems)
                    Console.WriteLine("setup:   - " + problem);
                Console.WriteLine("setup: done: (none)");
                Console.WriteLine("setup: not done: settings file, sample files");
                return;
            }
            done.Add("precheck");
            try {
                if (File.Exists(path)) {
                    string backup = path + ".bak";
                    File.Copy(path, backup, true);
                    TryRestrictPermissions(backup);
                    Console.WriteLine(lang.Format("setup.backup", backup));
                    done.Add("backup");
                }
                // 一時ファイルへ書いて権限を絞ってから置き換える。
                // 既存tmpは消してから書く (古い秘密が残らないように)。
                string tmpPath = path + ".tmp";
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
                doc.Save(tmpPath);
                TryRestrictPermissions(tmpPath);
                File.Move(tmpPath, path, true);
                done.Add("settings file");
                Console.WriteLine();
                Directory.CreateDirectory(botDir);
                foreach (var pair in SampleFiles(language)) {
                    string dest = Path.Combine(botDir, pair.Value);
                    string src = Path.Combine(baseDir, pair.Key);
                    if (!File.Exists(src))
                        src = Path.Combine(baseDir, pair.Key.Replace(".en.", "."));
                    if (File.Exists(src) && !File.Exists(dest))
                        File.Copy(src, dest);
                }
                done.Add("sample files");
            } catch (Exception ex) {
                Console.WriteLine("setup: failed: " + ex.GetType().Name);
                Console.WriteLine("setup: done: " + string.Join(", ", done));
                Console.WriteLine("setup: not done: "
                    + (done.Contains("settings file")
                        ? "sample files" : "settings file, sample files"));
                return;
            }
            Console.WriteLine(T("done"));
            Console.WriteLine(lang.Format("setup.bot_dir", botDir));
            Console.WriteLine(T("edit_hint"));
        }

        private static string Ask(string question, string defaultValue) {
            Console.Write(question + (defaultValue.Length > 0 ? " [" + defaultValue + "]" : "") + ": ");
            string? line = Console.ReadLine();
            if (line == null || line.Trim().Length == 0) return defaultValue;
            return line.Trim();
        }

        private static string AskPassword(string question, string hiddenNote) {
            if (Console.IsInputRedirected) {
                Console.Write(question + ": ");
                return (Console.ReadLine() ?? "").Trim();
            }
            Console.Write(question + hiddenNote);
            var chars = new List<char>();
            while (true) {
                var key = Console.ReadKey(true);
                if (key.Key == ConsoleKey.Enter) break;
                if (key.Key == ConsoleKey.Backspace && chars.Count > 0) chars.RemoveAt(chars.Count - 1);
                else if (!char.IsControl(key.KeyChar)) chars.Add(key.KeyChar);
            }
            Console.WriteLine();
            return new string(chars.ToArray());
        }
    }
}
