using LibreMetaverse;
using SecondBot.Client;

// 壊れたstats・挨拶履歴・日誌状態のファイルの退避 (issue #193 の続き)。
internal static class CorruptStateJsonTests {
    public static void Run() {
        TestCorruptStatsQuarantinedAndCountsRestart();
        TestNormalStatsPreserved();
        TestStatsPerBotDoNotMix();
        TestCorruptGreetHistoryQuarantinedAndRecordSaved();
        TestNormalGreetHistoryPreserved();
        TestCorruptSocialStateQuarantinedAndMarkSaved();
        TestNormalSocialStatePreserved();
        TestSocialStateSaveBlockedWhenQuarantineFails();
    }

    static string NewDirectory() {
        string dir = Path.Combine(Path.GetTempPath(),
            "2ndbot-statejson-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    static void TestCorruptStatsQuarantinedAndCountsRestart() {
        string dir = NewDirectory();
        try {
            string path = Path.Combine(dir, "stats.json");
            File.WriteAllText(path, "{ broken");
            var stats = new ConnectionStats(path);
            stats.RecordLogin();
            if (Directory.GetFiles(dir, "stats.json.corrupt-*").Length != 1)
                throw new Exception("corrupt stats file was not quarantined");
            string saved = File.ReadAllText(path);
            if (!saved.Contains("\"LoginCount\": 1"))
                throw new Exception("stats were not restarted after quarantine: " + saved);
            // 空ファイルも同じく退避する
            File.WriteAllText(path, "");
            stats.RecordDisconnect();
            if (Directory.GetFiles(dir, "stats.json.corrupt-*").Length != 2)
                throw new Exception("empty stats file was not quarantined");
            if (!File.ReadAllText(path).Contains("\"DisconnectCount\": 1"))
                throw new Exception("stats disconnect was not recorded after quarantine");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestNormalStatsPreserved() {
        string dir = NewDirectory();
        try {
            string path = Path.Combine(dir, "stats.json");
            File.WriteAllText(path,
                "{\"SinceUtc\":\"2026-12-01T00:00:00Z\",\"LoginCount\":5,"
                + "\"DisconnectCount\":2,\"LastLoginUtc\":\"\",\"LastDisconnectUtc\":\"\"}");
            new ConnectionStats(path).RecordLogin();
            string saved = File.ReadAllText(path);
            if (!saved.Contains("\"LoginCount\": 6") || !saved.Contains("\"DisconnectCount\": 2"))
                throw new Exception("normal stats counts were not preserved: " + saved);
            if (Directory.GetFiles(dir, "*.corrupt-*").Length != 0)
                throw new Exception("normal stats file was quarantined");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    // 複数BOT同時運用で保存先が共有されないこと (issue #198)。
    // 静的フィールド共有の頃は最後に作られたBOTのファイルに全員分が混ざった。
    static void TestStatsPerBotDoNotMix() {
        string dir = NewDirectory();
        try {
            string pathA = Path.Combine(dir, "a", "stats.json");
            string pathB = Path.Combine(dir, "b", "stats.json");
            var statsA = new ConnectionStats(pathA);
            var statsB = new ConnectionStats(pathB);
            statsA.RecordLogin();
            statsA.RecordLogin();
            statsB.RecordDisconnect();
            string savedA = File.ReadAllText(pathA);
            string savedB = File.ReadAllText(pathB);
            if (!savedA.Contains("\"LoginCount\": 2")
                    || !savedA.Contains("\"DisconnectCount\": 0"))
                throw new Exception("bot A stats mixed with bot B: " + savedA);
            if (!savedB.Contains("\"LoginCount\": 0")
                    || !savedB.Contains("\"DisconnectCount\": 1"))
                throw new Exception("bot B stats mixed with bot A: " + savedB);
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestCorruptGreetHistoryQuarantinedAndRecordSaved() {
        string dir = NewDirectory();
        try {
            string path = Path.Combine(dir, "greet-history.json");
            File.WriteAllText(path, "null");
            var history = new GreetHistory(path);
            var uuid = UUID.Random();
            DateTime now = new DateTime(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);
            if (history.RecentlyGreeted(uuid, now, 7))
                throw new Exception("corrupt greet history reported a greeting");
            if (Directory.GetFiles(dir, "greet-history.json.corrupt-*").Length != 1)
                throw new Exception("corrupt greet history was not quarantined");
            history.Record(uuid, now);
            var reloaded = new GreetHistory(path);
            if (!reloaded.RecentlyGreeted(uuid, now.AddDays(1), 7))
                throw new Exception("greet record was not saved after quarantine");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestNormalGreetHistoryPreserved() {
        string dir = NewDirectory();
        try {
            string path = Path.Combine(dir, "greet-history.json");
            var uuid = UUID.Random();
            DateTime now = new DateTime(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);
            File.WriteAllText(path, "{\"" + uuid + "\":\"" + now.ToString("o") + "\"}");
            var history = new GreetHistory(path);
            if (!history.RecentlyGreeted(uuid, now.AddDays(1), 7))
                throw new Exception("normal greet history was not loaded");
            if (Directory.GetFiles(dir, "*.corrupt-*").Length != 0)
                throw new Exception("normal greet history was quarantined");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestCorruptSocialStateQuarantinedAndMarkSaved() {
        string dir = NewDirectory();
        try {
            string path = Path.Combine(dir, "social-state.json");
            File.WriteAllText(path, "{ broken");
            var store = new SocialStateStore(dir);
            if (store.LastDraftDateJst != "")
                throw new Exception("corrupt social state reported a draft date");
            if (Directory.GetFiles(dir, "social-state.json.corrupt-*").Length != 1)
                throw new Exception("corrupt social state was not quarantined");
            store.MarkDraftDateJst("2026-12-29");
            if (new SocialStateStore(dir).LastDraftDateJst != "2026-12-29")
                throw new Exception("social state was not saved after quarantine");
            // 読み取りを経由せず保存だけでも退避する
            File.WriteAllText(path, "");
            new SocialStateStore(dir).MarkDraftDateJst("2026-12-30");
            if (Directory.GetFiles(dir, "social-state.json.corrupt-*").Length != 2)
                throw new Exception("empty social state was not quarantined on save");
            if (new SocialStateStore(dir).LastDraftDateJst != "2026-12-30")
                throw new Exception("social state save-only path did not save");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestNormalSocialStatePreserved() {
        string dir = NewDirectory();
        try {
            var store = new SocialStateStore(dir);
            store.MarkDraftDateJst("2026-12-28");
            if (new SocialStateStore(dir).LastDraftDateJst != "2026-12-28")
                throw new Exception("normal social state was not preserved");
            if (Directory.GetFiles(dir, "*.corrupt-*").Length != 0)
                throw new Exception("normal social state was quarantined");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    static void TestSocialStateSaveBlockedWhenQuarantineFails() {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        // root では読み取り専用ディレクトリでも rename できてしまう
        if (Environment.UserName == "root") return;
        string dir = NewDirectory();
        try {
            string path = Path.Combine(dir, "social-state.json");
            File.WriteAllText(path, "{ broken");
            // ディレクトリを読み取り専用にして退避 (rename) を失敗させる
            File.SetUnixFileMode(dir,
                UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var store = new SocialStateStore(dir);
            store.MarkDraftDateJst("2026-12-29");
            if (File.ReadAllText(path) != "{ broken")
                throw new Exception("corrupt social state was overwritten while save blocked");
            // 壊れたファイルを消せば保存停止が解けて保存できる
            File.SetUnixFileMode(dir, UnixFileMode.UserRead
                | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.Delete(path);
            store.MarkDraftDateJst("2026-12-29");
            if (new SocialStateStore(dir).LastDraftDateJst != "2026-12-29")
                throw new Exception("social state save did not resume after corrupt file removed");
        } finally {
            File.SetUnixFileMode(dir, UnixFileMode.UserRead
                | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(dir, true);
        }
    }
}
