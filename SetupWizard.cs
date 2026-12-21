using System.Xml.Linq;

namespace SecondBot.Client {
    // 初回セットアップ: 質問に答えるだけで .settings.xml を作る。
    // 使い方: ./2ndbot --setup
    public static class SetupWizard {
        public static void Run() {
            Console.WriteLine("2ndbot セットアップ");
            Console.WriteLine("質問に答えると .settings.xml を作ります。空欄でEnterすると既定値になります。");
            Console.WriteLine();
            string firstname = Ask("BOTのfirstname (Second Lifeのアカウント名)", "");
            // 最近作ったアカウントはlastnameを選ぶ場面がなく "Resident" 扱い。
            // 名前にlastnameが付いていない人は空欄でEnterしてもらう。
            string lastname = Ask("BOTのlastname (名前にlastnameが無い最近のアカウントは空欄でEnter)", "Resident");
            string password = AskPassword("BOTのパスワード");
            string nickname = Ask("呼び名 nickname (話しかけるときの名前)", firstname.ToLower());
            // ownerは発言者名 ("Firstname Lastname") と比較されるので分けて聞く。
            string ownerFirst = Ask("あなたのfirstname (オーナー。強い操作ができる人)", "");
            string ownerLast = Ask("あなたのlastname (名前にlastnameが無い最近のアカウントは空欄でEnter)", "Resident");
            string owner = (ownerFirst + " " + ownerLast).Trim();
            string firstPerson = Ask("一人称", "ボク");
            Console.WriteLine("Gemini APIキーは Google AI Studio (https://aistudio.google.com/apikey) で無料発行できます。");
            string geminiKey = Ask("Gemini APIキー (無ければ空欄)", "");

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
                Console.WriteLine("既存の設定を " + backup + " に退避しました。");
            }
            doc.Save(path);
            try {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            } catch { }
            Console.WriteLine();
            string botDir = Path.Combine("bots", firstname + "_" + lastname);
            Directory.CreateDirectory(botDir);
            var samples = new Dictionary<string, string> {
                { "friends_sample.json", "friends.json" },
                { "patrol_sample.json", "patrol.json" },
                { "dances_sample.json", "dances.json" },
                { "prompt_sample.txt", "prompt.txt" },
                { "examples_sample.txt", "examples.txt" },
                { "gestures_sample.json", "gestures.json" },
                { "notecard_sample.txt", "notecard.txt" },
            };
            foreach (var pair in samples) {
                string dest = Path.Combine(botDir, pair.Value);
                if (File.Exists(pair.Key) && !File.Exists(dest)) File.Copy(pair.Key, dest);
            }
            Console.WriteLine(".settings.xml を作りました。次はそのまま ./2ndbot で起動できます。");
            Console.WriteLine("BOTフォルダ " + botDir + "/ を作り、サンプル一式を置きました。");
            Console.WriteLine("巡回 (patrol.json) や友達リスト (friends.json) はその中を編集してください。");
        }

        private static string Ask(string question, string defaultValue) {
            Console.Write(question + (defaultValue.Length > 0 ? " [" + defaultValue + "]" : "") + ": ");
            string? line = Console.ReadLine();
            if (line == null || line.Trim().Length == 0) return defaultValue;
            return line.Trim();
        }

        private static string AskPassword(string question) {
            if (Console.IsInputRedirected) {
                Console.Write(question + ": ");
                return (Console.ReadLine() ?? "").Trim();
            }
            Console.Write(question + " (入力は表示されません): ");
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
