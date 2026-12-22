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
                { "friends_sample.json", "friends.json" },
                { "patrol_sample.json", "patrol.json" },
                { "dances_sample.json", "dances.json" },
                { $"prompt_sample{suffix}.txt", "prompt.txt" },
                { $"examples_sample{suffix}.txt", "examples.txt" },
                { "gestures_sample.json", "gestures.json" },
                { $"notecard_sample{suffix}.txt", "notecard.txt" },
            };
        }

        public static void Run() {
            Console.WriteLine("2ndbot setup / セットアップ");
            string language = NormalizeLanguage(Ask("Language / 言語 (ja=日本語, en=English)", "ja"));
            bool en = language == "en";
            string T(string ja, string english) => en ? english : ja;

            Console.WriteLine(T("質問に答えると .settings.xml を作ります。空欄でEnterすると既定値になります。",
                "Answer the questions to create .settings.xml. Press Enter for the default value."));
            Console.WriteLine();
            string firstname = Ask(T("BOTのfirstname (Second Lifeのアカウント名)",
                "BOT firstname (Second Life account name)"), "");
            // 最近作ったアカウントはlastnameを選ぶ場面がなく "Resident" 扱い。
            // 名前にlastnameが付いていない人は空欄でEnterしてもらう。
            string lastname = Ask(T("BOTのlastname (名前にlastnameが無い最近のアカウントは空欄でEnter)",
                "BOT lastname (newer accounts have none; just press Enter)"), "Resident");
            string password = AskPassword(T("BOTのパスワード", "BOT password"), en);
            string nickname = Ask(T("呼び名 nickname (話しかけるときの名前)",
                "Nickname (the name people call the BOT by)"), firstname.ToLower());
            // ownerは発言者名 ("Firstname Lastname") と比較されるので分けて聞く。
            string ownerFirst = Ask(T("あなたのfirstname (オーナー。強い操作ができる人)",
                "Your firstname (owner; can use strong operations)"), "");
            string ownerLast = Ask(T("あなたのlastname (名前にlastnameが無い最近のアカウントは空欄でEnter)",
                "Your lastname (newer accounts have none; just press Enter)"), "Resident");
            string owner = (ownerFirst + " " + ownerLast).Trim();
            string firstPerson = Ask(T("一人称", "First-person pronoun"), en ? "I" : "ボク");
            Console.WriteLine(T("Gemini APIキーは Google AI Studio (https://aistudio.google.com/apikey) で無料発行できます。",
                "You can get a free Gemini API key at Google AI Studio (https://aistudio.google.com/apikey)."));
            string geminiKey = Ask(T("Gemini APIキー (無ければ空欄)", "Gemini API key (blank if none)"), "");

            var bot = new XElement("bot",
                new XElement("firstname", firstname),
                new XElement("lastname", lastname),
                new XElement("password", password),
                new XElement("nickname", nickname),
                new XElement("owner", owner),
                new XElement("first_person", firstPerson));
            if (geminiKey.Length > 0) bot.Add(new XElement("gemini_apikey", geminiKey));
            var doc = new XDocument(new XElement("settings", bot));
            string path = Constants.SETTING_XML_FILENAME;
            if (File.Exists(path)) {
                string backup = path + ".bak";
                File.Copy(path, backup, true);
                Console.WriteLine(T($"既存の設定を {backup} に退避しました。",
                    $"Moved the existing settings to {backup}."));
            }
            doc.Save(path);
            try {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            } catch { }
            Console.WriteLine();
            string botDir = Path.Combine("bots", firstname + "_" + lastname);
            Directory.CreateDirectory(botDir);
            foreach (var pair in SampleFiles(language)) {
                string dest = Path.Combine(botDir, pair.Value);
                if (File.Exists(pair.Key) && !File.Exists(dest)) File.Copy(pair.Key, dest);
            }
            Console.WriteLine(T(".settings.xml を作りました。次はそのまま ./2ndbot で起動できます。",
                "Created .settings.xml. Start the BOT with ./2ndbot."));
            Console.WriteLine(T($"BOTフォルダ {botDir}/ を作り、サンプル一式を置きました。",
                $"Created the BOT folder {botDir}/ with sample files."));
            Console.WriteLine(T("巡回 (patrol.json) や友達リスト (friends.json) はその中を編集してください。",
                "Edit patrol.json / friends.json in there as you like."));
        }

        private static string Ask(string question, string defaultValue) {
            Console.Write(question + (defaultValue.Length > 0 ? " [" + defaultValue + "]" : "") + ": ");
            string? line = Console.ReadLine();
            if (line == null || line.Trim().Length == 0) return defaultValue;
            return line.Trim();
        }

        private static string AskPassword(string question, bool en = false) {
            if (Console.IsInputRedirected) {
                Console.Write(question + ": ");
                return (Console.ReadLine() ?? "").Trim();
            }
            Console.Write(question + (en ? " (input is hidden): " : " (入力は表示されません): "));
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
