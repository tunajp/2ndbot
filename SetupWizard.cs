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
            string path = Constants.SETTING_XML_FILENAME;
            if (File.Exists(path)) {
                string backup = path + ".bak";
                File.Copy(path, backup, true);
                if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) {
                    try {
                        File.SetUnixFileMode(backup,
                            UnixFileMode.UserRead | UnixFileMode.UserWrite);
                    } catch { }
                }
                Console.WriteLine(lang.Format("setup.backup", backup));
            }
            // 一時ファイルへ書いて権限を絞ってから置き換える。
            // 途中終了で秘密ファイルが壊れたり緩い権限で残ったりしない。
            string tmpPath = path + ".tmp";
            doc.Save(tmpPath);
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) {
                try {
                    File.SetUnixFileMode(tmpPath,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite);
                } catch { }
            }
            File.Move(tmpPath, path, true);
            Console.WriteLine();
            string botDir = Path.Combine("bots", firstname + "_" + lastname);
            Directory.CreateDirectory(botDir);
            foreach (var pair in SampleFiles(language)) {
                string dest = Path.Combine(botDir, pair.Value);
                // 言語版サンプルが無い場合は日本語版 (サフィックスなし) にフォールバックする。
                string src = pair.Key;
                if (!File.Exists(src)) src = src.Replace(".en.", ".");
                if (File.Exists(src) && !File.Exists(dest)) File.Copy(src, dest);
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
