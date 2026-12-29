using LibreMetaverse;
using SecondBot.Client;

// 壊れた呼び名・誕生日・タイムゾーンのファイルの退避 (issue #191)。
internal static class CorruptPersonalJsonTests {
    public static void Run() {
        TestCorruptNamesQuarantinedAndNewEntrySaved();
        TestEmptyBirthdaysAndNullTimezonesQuarantined();
        TestNormalFilesUntouched();
        TestGenerationsCapped();
        TestSaveBlockedWhenQuarantineFails();
    }

    static string NewDirectory() {
        string dir = Path.Combine(Path.GetTempPath(),
            "2ndbot-personaljson-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static void TestCorruptNamesQuarantinedAndNewEntrySaved() {
        string dir = NewDirectory();
        try {
            string path = Path.Combine(dir, "names.json");
            File.WriteAllText(path, "{ this is not json");
            var uuid = UUID.Random();
            var store = new NameMemoryStore(dir);
            if (!store.SetCallName(uuid, "Someone", "そめ"))
                throw new Exception("set call name failed");
            string[] quarantined = Directory.GetFiles(dir, "names.json.corrupt-*");
            if (quarantined.Length != 1)
                throw new Exception("corrupt names file was not quarantined");
            if (File.ReadAllText(quarantined[0]) != "{ this is not json")
                throw new Exception("quarantined names content changed");
            var reopened = new NameMemoryStore(dir);
            if (reopened.Get(uuid)?.CallName != "そめ")
                throw new Exception("new name entry was not saved after quarantine");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestEmptyBirthdaysAndNullTimezonesQuarantined() {
        string dir = NewDirectory();
        try {
            File.WriteAllText(Path.Combine(dir, "birthdays.json"), "");
            File.WriteAllText(Path.Combine(dir, "timezones.json"), "null");
            var uuid = UUID.Random();
            var birthdays = new BirthdayMemoryStore(dir);
            if (!birthdays.SetBirthday(uuid, "Someone", 1, 2, fromIm: true))
                throw new Exception("set birthday failed");
            var timezones = new TimezoneMemoryStore(dir);
            if (!timezones.Set(uuid, "Someone", 540, "JST"))
                throw new Exception("set timezone failed");
            if (Directory.GetFiles(dir, "birthdays.json.corrupt-*").Length != 1)
                throw new Exception("empty birthdays file was not quarantined");
            if (Directory.GetFiles(dir, "timezones.json.corrupt-*").Length != 1)
                throw new Exception("null timezones file was not quarantined");
            if (new BirthdayMemoryStore(dir).Get(uuid)?.Month != 1)
                throw new Exception("new birthday was not saved after quarantine");
            if (new TimezoneMemoryStore(dir).Get(uuid)?.OffsetMinutes != 540)
                throw new Exception("new timezone was not saved after quarantine");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestNormalFilesUntouched() {
        string dir = NewDirectory();
        try {
            var uuid = UUID.Random();
            var store = new NameMemoryStore(dir);
            store.SetCallName(uuid, "Someone", "そめ");
            var reopened = new NameMemoryStore(dir);
            if (reopened.Get(uuid)?.CallName != "そめ")
                throw new Exception("normal names file was not loaded");
            if (Directory.GetFiles(dir, "*.corrupt-*").Length != 0)
                throw new Exception("normal names file was quarantined");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestGenerationsCapped() {
        string dir = NewDirectory();
        try {
            for (int i = 1; i <= CorruptJsonGuard.MaxGenerations + 2; i++)
                File.WriteAllText(Path.Combine(dir,
                    "names.json.corrupt-20260101-00000" + i), "old " + i);
            File.WriteAllText(Path.Combine(dir, "names.json"), "{ broken");
            var store = new NameMemoryStore(dir);
            store.SetCallName(UUID.Random(), "Someone", "そめ");
            if (Directory.GetFiles(dir, "names.json.corrupt-*").Length
                    != CorruptJsonGuard.MaxGenerations)
                throw new Exception("quarantine generations were not capped");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestSaveBlockedWhenQuarantineFails() {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        // root では読み取り専用ディレクトリでも rename できてしまう
        if (Environment.UserName == "root") return;
        string dir = NewDirectory();
        try {
            string path = Path.Combine(dir, "names.json");
            File.WriteAllText(path, "{ broken");
            // ディレクトリを読み取り専用にして退避 (rename) を失敗させる
            File.SetUnixFileMode(dir,
                UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var uuid = UUID.Random();
            var store = new NameMemoryStore(dir);
            store.SetCallName(uuid, "Someone", "そめ");
            if (File.ReadAllText(path) != "{ broken")
                throw new Exception("corrupt file was overwritten while save blocked");
            // 壊れたファイルを消せば保存停止が解けて保存できる
            File.SetUnixFileMode(dir, UnixFileMode.UserRead
                | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.Delete(path);
            store.SetCallName(uuid, "Someone", "そめ");
            if (new NameMemoryStore(dir).Get(uuid)?.CallName != "そめ")
                throw new Exception("save did not resume after corrupt file removed");
        } finally {
            File.SetUnixFileMode(dir, UnixFileMode.UserRead
                | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(dir, true);
        }
    }
}
