using LibreMetaverse;
using SecondBot.Client;

// 設定ファイルまわりの残り (issue #200):
// Lang再読み込み・移行コピー範囲・保存停止中の変更合流・
// 挨拶履歴の外部変更反映。
internal static class ConfigLeftoversTests {
    public static void Run() {
        TestLangReload();
        TestMigrationCopyScope();
        TestGreetHistoryExternalEdit();
        TestBlockedChangesMergedOnRepair();
    }

    static string NewDirectory() {
        string dir = Path.Combine(Path.GetTempPath(),
            "2ndbot-leftovers-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static void BumpMtime(string path) {
        File.SetLastWriteTimeUtc(path,
            File.GetLastWriteTimeUtc(path).AddSeconds(2));
    }

    static void TestLangReload() {
        string dir = NewDirectory();
        try {
            string langDir = Path.Combine(dir, "lang");
            Directory.CreateDirectory(langDir);
            string path = Path.Combine(langDir, "ja.json");
            File.WriteAllText(path, "{\"test.only\":\"first\"}");
            var lang = Lang.Load("ja", dir);
            if (lang.Get("test.only") != "first")
                throw new Exception("lang override was not loaded");
            int version = lang.Version;

            // 編集が再起動なしで反映される
            File.WriteAllText(path, "{\"test.only\":\"second\"}");
            BumpMtime(path);
            lang.ReloadIfChanged(force: true);
            if (lang.Get("test.only") != "second")
                throw new Exception("lang edit was not reloaded");
            if (lang.Version != version + 1)
                throw new Exception("lang version did not increase on reload");

            // 壊れた編集では前の文面を保持する
            File.WriteAllText(path, "{ broken");
            BumpMtime(path);
            lang.ReloadIfChanged(force: true);
            if (lang.Get("test.only") != "second")
                throw new Exception("broken lang edit replaced previous strings");

            // 直せば反映される
            File.WriteAllText(path, "{\"test.only\":\"third\"}");
            BumpMtime(path);
            lang.ReloadIfChanged(force: true);
            if (lang.Get("test.only") != "third")
                throw new Exception("fixed lang edit was not reloaded");

            // 削除も反映される (同梱版に無いキーはキー自体へ戻る)
            File.Delete(path);
            lang.ReloadIfChanged(force: true);
            if (lang.Get("test.only") != "test.only")
                throw new Exception("lang file deletion was not reflected");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestMigrationCopyScope() {
        string dir = NewDirectory();
        try {
            string baseDir = Path.Combine(dir, "legacy");
            string botDir = Path.Combine(dir, "bots", "Bot_Resident");
            void Write(string relative, string text) {
                string full = Path.Combine(baseDir, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, text);
            }
            Write("friends.json", "[]");
            Write(Path.Combine("log", "Bot_Resident", "chat.txt"), "mine");
            Write(Path.Combine("log", "Other_Resident", "chat.txt"), "other");
            Write(Path.Combine("log", "diary", "2026-01-01.md"), "diary");
            Write(Path.Combine("log", "stats.json"), "{}");
            Write(Path.Combine("log", "disk.json"), "{}");
            Write(Path.Combine("memory", "names.json"), "{}");
            string uuid = UUID.Random().ToString();
            Write(Path.Combine("memory", uuid + ".json"), "{}");
            Write(Path.Combine("memory", "names.json.tmp"), "tmp");
            Write(Path.Combine("memory", "names.json.corrupt-20260101-000000"), "old");
            Write(Path.Combine("memory", "unknown.json"), "{}");

            int copied = BotData.MigrateLegacyFiles(baseDir, "Bot_Resident", botDir);
            if (copied < 0)
                throw new Exception("legacy migration did not run");
            bool Exists(string relative) => File.Exists(Path.Combine(botDir, relative));
            if (!Exists("friends.json")
                    || !Exists(Path.Combine("log", "Bot_Resident", "chat.txt"))
                    || !Exists(Path.Combine("log", "diary", "2026-01-01.md"))
                    || !Exists(Path.Combine("log", "stats.json"))
                    || !Exists(Path.Combine("memory", "names.json"))
                    || !Exists(Path.Combine("memory", uuid + ".json")))
                throw new Exception("needed legacy files were not copied");
            if (Exists(Path.Combine("log", "Other_Resident", "chat.txt"))
                    || Exists(Path.Combine("log", "disk.json"))
                    || Exists(Path.Combine("memory", "names.json.tmp"))
                    || Exists(Path.Combine("memory", "names.json.corrupt-20260101-000000"))
                    || Exists(Path.Combine("memory", "unknown.json")))
                throw new Exception("unneeded legacy files were copied");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestGreetHistoryExternalEdit() {
        string dir = NewDirectory();
        try {
            string path = Path.Combine(dir, "greet-history.json");
            var history = new GreetHistory(path);
            var a = UUID.Random();
            var b = UUID.Random();
            DateTime now = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
            history.Record(a, now);
            if (!history.RecentlyGreeted(a, now.AddDays(1), 7))
                throw new Exception("greet record was not kept");

            // 外部編集 (A削除・B追加) が反映される
            File.WriteAllText(path,
                "{\"" + b + "\":\"" + now.ToString("o") + "\"}");
            BumpMtime(path);
            if (history.RecentlyGreeted(a, now.AddDays(1), 7))
                throw new Exception("externally removed greet entry still reported");
            if (!history.RecentlyGreeted(b, now.AddDays(1), 7))
                throw new Exception("externally added greet entry was not reflected");

            // 外部削除も反映される
            File.Delete(path);
            if (history.RecentlyGreeted(b, now.AddDays(1), 7))
                throw new Exception("greet history deletion was not reflected");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    // 保存停止中 (退避失敗) の変更が、ファイル修復後の読み直しで
    // 消えずに合流すること。root では読み取り専用でも rename できる
    // ため、その環境では自己スキップする (nobody 実行で確認する)。
    static void TestBlockedChangesMergedOnRepair() {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        if (Environment.UserName == "root") return;
        TestBlockedNameMerged();
        TestBlockedGreetMerged();
        TestBlockedSocialMerged();
        TestBlockedStatsMerged();
        TestBlockedChatMerged();
    }

    static void MakeReadOnly(string dir) =>
        File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);

    static void MakeWritable(string dir) =>
        File.SetUnixFileMode(dir, UnixFileMode.UserRead
            | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

    static void TestBlockedNameMerged() {
        string dir = NewDirectory();
        try {
            string path = Path.Combine(dir, "names.json");
            File.WriteAllText(path, "{ broken");
            MakeReadOnly(dir);
            var store = new NameMemoryStore(dir);
            var mine = UUID.Random();
            var external = UUID.Random();
            store.SetCallName(mine, "Mine Resident", "みーちゃん");
            if (File.ReadAllText(path) != "{ broken")
                throw new Exception("corrupt names file was overwritten while blocked");
            MakeWritable(dir);
            File.WriteAllText(path, "{\"Names\":{\"" + external
                + "\":{\"DisplayName\":\"Ext Resident\",\"Reading\":\"\","
                + "\"CallName\":\"えくす\",\"Updated\":\"\"}}}");
            BumpMtime(path);
            if (store.Get(mine)?.CallName != "みーちゃん")
                throw new Exception("name set while blocked was lost on repair");
            if (store.Get(external)?.CallName != "えくす")
                throw new Exception("external name entry was lost on merge");
            string saved = File.ReadAllText(path);
            if (!saved.Contains(mine.ToString()) || !saved.Contains(external.ToString()))
                throw new Exception("merged names were not saved: " + saved);
        } finally {
            MakeWritable(dir);
            Directory.Delete(dir, true);
        }
    }

    static void TestBlockedGreetMerged() {
        string dir = NewDirectory();
        try {
            string path = Path.Combine(dir, "greet-history.json");
            File.WriteAllText(path, "{ broken");
            MakeReadOnly(dir);
            var history = new GreetHistory(path);
            var mine = UUID.Random();
            var external = UUID.Random();
            DateTime now = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
            history.Record(mine, now);
            MakeWritable(dir);
            File.WriteAllText(path,
                "{\"" + external + "\":\"" + now.ToString("o") + "\"}");
            BumpMtime(path);
            if (!history.RecentlyGreeted(mine, now.AddDays(1), 7))
                throw new Exception("greet recorded while blocked was lost on repair");
            if (!history.RecentlyGreeted(external, now.AddDays(1), 7))
                throw new Exception("external greet entry was lost on merge");
            string saved = File.ReadAllText(path);
            if (!saved.Contains(mine.ToString()) || !saved.Contains(external.ToString()))
                throw new Exception("merged greet history was not saved: " + saved);
        } finally {
            MakeWritable(dir);
            Directory.Delete(dir, true);
        }
    }

    static void TestBlockedSocialMerged() {
        string dir = NewDirectory();
        try {
            string path = Path.Combine(dir, "social-state.json");
            File.WriteAllText(path, "{ broken");
            MakeReadOnly(dir);
            var store = new SocialStateStore(dir);
            store.MarkDraftDateJst("2026-12-30");
            MakeWritable(dir);
            File.WriteAllText(path, "{\"LastDraftDateJst\":\"2026-12-29\"}");
            BumpMtime(path);
            if (store.LastDraftDateJst != "2026-12-30")
                throw new Exception("draft date marked while blocked was lost on repair");
            if (new SocialStateStore(dir).LastDraftDateJst != "2026-12-30")
                throw new Exception("merged draft date was not saved");
        } finally {
            MakeWritable(dir);
            Directory.Delete(dir, true);
        }
    }

    static void TestBlockedStatsMerged() {
        string dir = NewDirectory();
        try {
            string path = Path.Combine(dir, "stats.json");
            File.WriteAllText(path, "{ broken");
            MakeReadOnly(dir);
            var stats = new ConnectionStats(path);
            stats.RecordLogin();
            stats.RecordLogin();
            MakeWritable(dir);
            File.WriteAllText(path,
                "{\"SinceUtc\":\"2026-12-01T00:00:00Z\",\"LoginCount\":5,"
                + "\"DisconnectCount\":2,\"LastLoginUtc\":\"\",\"LastDisconnectUtc\":\"\"}");
            BumpMtime(path);
            stats.RecordDisconnect();
            string saved = File.ReadAllText(path);
            if (!saved.Contains("\"LoginCount\": 7")
                    || !saved.Contains("\"DisconnectCount\": 3"))
                throw new Exception("stats recorded while blocked were lost: " + saved);
        } finally {
            MakeWritable(dir);
            Directory.Delete(dir, true);
        }
    }

    static void TestBlockedChatMerged() {
        string dir = NewDirectory();
        try {
            var uuid = UUID.Random();
            string path = Path.Combine(dir, uuid + ".json");
            File.WriteAllText(path, "{ broken");
            MakeReadOnly(dir);
            var store = new ChatMemoryStore(dir);
            store.AddTurn(uuid, "Partner Resident", "blocked hello", "blocked reply");
            if (File.ReadAllText(path) != "{ broken")
                throw new Exception("corrupt chat memory was overwritten while blocked");
            MakeWritable(dir);
            File.WriteAllText(path,
                "{\"Uuid\":\"" + uuid + "\",\"Name\":\"Partner Resident\","
                + "\"Summary\":\"\",\"Turns\":[{\"User\":\"old hello\","
                + "\"Assistant\":\"old reply\",\"Time\":\"2026/12/29 12:00:00\"}],"
                + "\"Updated\":\"\",\"ManualVersionOffered\":0}");
            BumpMtime(path);
            var turns = store.GetTurns(uuid);
            if (turns.Count != 2
                    || turns[0].User != "old hello"
                    || turns[1].User != "blocked hello")
                throw new Exception("chat turns while blocked were not merged: "
                    + string.Join("/", turns.Select(t => t.User)));
            string saved = File.ReadAllText(path);
            if (!saved.Contains("old hello") || !saved.Contains("blocked hello"))
                throw new Exception("merged chat memory was not saved: " + saved);
        } finally {
            MakeWritable(dir);
            Directory.Delete(dir, true);
        }
    }
}
