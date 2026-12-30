using SecondBot.Client;

// 壊れた設定ファイルの再読み込み抑制 (issue #195)。
// 同じmtimeの失敗では再試行間隔を空け、例外ログは初回と10回ごとだけ。
internal static class ConfigReloadGateTests {
    public static void Run() {
        TestSuccessSkipsSameMtime();
        TestFailureBackoffAndLogSuppression();
        TestMtimeChangeRetriesImmediately();
        TestResetReloadsSameMtime();
        TestSecurityStoreRecoversAfterFix();
        TestDeletionResetsToDefaults();
        TestNullRootKeepsPrevious();
        TestSettingsParseGuards();
        TestDancesValidation();
        TestPromptCacheAndDeletion();
    }

    static void Check(bool condition, string message) {
        if (!condition) throw new Exception(message);
    }

    static void TestSuccessSkipsSameMtime() {
        var gate = new ConfigReloadGate();
        var mtime = new DateTime(2026, 12, 30, 1, 0, 0, DateTimeKind.Utc);
        var now = mtime;
        Check(gate.ShouldAttempt(mtime, now), "first load should be attempted");
        gate.Succeeded(mtime);
        Check(!gate.ShouldAttempt(mtime, now.AddHours(1)),
            "same mtime after success should be skipped");
        // バックアップ復元等で古いmtimeのファイルに置き換わっても読み直す
        Check(gate.ShouldAttempt(mtime.AddHours(-1), now),
            "different (older) mtime should be attempted");
    }

    static void TestFailureBackoffAndLogSuppression() {
        var gate = new ConfigReloadGate();
        var mtime = new DateTime(2026, 12, 30, 1, 0, 0, DateTimeKind.Utc);
        var now = mtime;
        Check(gate.ShouldAttempt(mtime, now), "first attempt");
        Check(gate.Failed(mtime, now), "first failure should log");
        // 初回失敗後は5秒空ける (書き込み途中の一時失敗対策)
        Check(!gate.ShouldAttempt(mtime, now.AddSeconds(4)),
            "retry within 5s should be suppressed");
        Check(gate.ShouldAttempt(mtime, now.AddSeconds(5)),
            "retry after 5s should be attempted");
        Check(!gate.Failed(mtime, now.AddSeconds(5)),
            "second failure should not log");
        // 以降は60秒間隔
        Check(!gate.ShouldAttempt(mtime, now.AddSeconds(64)),
            "retry within 60s should be suppressed");
        Check(gate.ShouldAttempt(mtime, now.AddSeconds(65)),
            "retry after 60s should be attempted");
        // 10回目の連続失敗で再警告する
        bool loggedAt10 = false;
        var t = now.AddSeconds(65);
        for (int i = 3; i <= 10; i++) {
            bool log = gate.Failed(mtime, t);
            if (i < 10) Check(!log, "failure " + i + " should not log");
            else loggedAt10 = log;
            t = t.AddSeconds(60);
        }
        Check(loggedAt10, "10th consecutive failure should log again");
        Check(gate.ConsecutiveFailures == 10, "failure count should be kept");
    }

    static void TestMtimeChangeRetriesImmediately() {
        var gate = new ConfigReloadGate();
        var mtime = new DateTime(2026, 12, 30, 1, 0, 0, DateTimeKind.Utc);
        gate.Failed(mtime, mtime);
        Check(!gate.ShouldAttempt(mtime, mtime.AddSeconds(1)),
            "same broken mtime should wait");
        // 運用者が直してmtimeが変われば即再試行し、失敗ログも改めて出る
        var fixedMtime = mtime.AddSeconds(2);
        Check(gate.ShouldAttempt(fixedMtime, mtime.AddSeconds(2)),
            "changed mtime should retry immediately");
        Check(gate.Failed(fixedMtime, mtime.AddSeconds(2)),
            "failure of a new mtime should log");
        gate.Succeeded(fixedMtime);
        Check(gate.ConsecutiveFailures == 0, "success resets failures");
        Check(!gate.ShouldAttempt(fixedMtime, mtime.AddHours(1)),
            "loaded mtime should be skipped");
    }

    static void TestResetReloadsSameMtime() {
        var gate = new ConfigReloadGate();
        var mtime = new DateTime(2026, 12, 30, 1, 0, 0, DateTimeKind.Utc);
        gate.Succeeded(mtime);
        gate.Reset();
        Check(gate.ShouldAttempt(mtime, mtime),
            "after reset (file deleted and restored) same mtime reloads");
    }

    static void TestSecurityStoreRecoversAfterFix() {
        string dir = Path.Combine(Path.GetTempPath(),
            "2ndbot-configgate-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            string path = Path.Combine(dir, "security.json");
            File.WriteAllText(path, "{ broken");
            var store = new SecuritySettingsStore(path);
            // 壊れている間は安全側の既定値のまま、何度読んでも同じ
            Check(store.Current.DailyApiLimitValue == 400,
                "broken security.json should keep safe defaults");
            Check(store.Current.DailyApiLimitValue == 400,
                "repeated reads while broken should keep defaults");
            // 直してmtimeを進めれば即反映される
            File.WriteAllText(path, "{ \"DailyApiLimit\": 123 }");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));
            Check(store.Current.DailyApiLimitValue == 123,
                "fixed security.json should be loaded immediately");
            // 再び壊れても前の設定を保持する
            File.WriteAllText(path, "{ broken again");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(4));
            Check(store.Current.DailyApiLimitValue == 123,
                "broken again should keep previous settings");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    // security.json は読めた後に消えたら前設定を保持する (issue #200)。
    // friends.json の削除反映は従来どおり。
    static void TestDeletionResetsToDefaults() {
        string dir = Path.Combine(Path.GetTempPath(),
            "2ndbot-configgate-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            string path = Path.Combine(dir, "security.json");
            File.WriteAllText(path, "{ \"DailyApiLimit\": 123 }");
            var store = new SecuritySettingsStore(path);
            Check(store.Current.DailyApiLimitValue == 123, "loaded before deletion");
            File.Delete(path);
            Check(store.Current.DailyApiLimitValue == 123,
                "deleted security.json should keep previous settings");

            string friendsPath = Path.Combine(dir, "friends.json");
            var shared = new SharedMemoryStore(dir);
            File.WriteAllText(friendsPath,
                "[{\"Uuid\":\"11111111-1111-1111-1111-111111111111\",\"Name\":\"A\"}]");
            Check(shared.IsFriend(new LibreMetaverse.UUID(
                "11111111-1111-1111-1111-111111111111")), "friend loaded");
            File.Delete(friendsPath);
            Check(!shared.IsFriend(new LibreMetaverse.UUID(
                "11111111-1111-1111-1111-111111111111")),
                "deleted friends.json should revoke friend status");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    // null ルートは壊れた扱いで前の設定を保持する
    static void TestNullRootKeepsPrevious() {
        string dir = Path.Combine(Path.GetTempPath(),
            "2ndbot-configgate-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            string path = Path.Combine(dir, "security.json");
            File.WriteAllText(path, "{ \"DailyApiLimit\": 123 }");
            var store = new SecuritySettingsStore(path);
            Check(store.Current.DailyApiLimitValue == 123, "loaded");
            File.WriteAllText(path, "null");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));
            Check(store.Current.DailyApiLimitValue == 123,
                "null security.json should keep previous settings");
        } finally {
            Directory.Delete(dir, true);
        }
    }

    // .settings.xml: 空・不正owner_uuid・空白必須項目は不正、空intent_modeは既定
    static void TestSettingsParseGuards() {
        bool Throws(string xml) {
            try { BotSettings.Parse(xml); return false; }
            catch { return true; }
        }
        string Bot(string extra = "", string first = "Alpha") =>
            "<settings><bot><firstname>" + first + "</firstname>"
            + "<lastname>Resident</lastname><password>pw</password>"
            + "<nickname>nick</nickname><owner>Owner Name</owner>"
            + extra + "</bot></settings>";
        Check(Throws("<other></other>"), "wrong root should be invalid");
        Check(Throws(Bot(first: "  ")), "blank firstname should be invalid");
        Check(BotSettings.Parse(Bot("<owner_uuid>not-a-uuid</owner_uuid>"))[0]
                .OwnerUuid == null, "invalid owner_uuid falls back to name");
        Check(BotSettings.Parse(Bot("<intent_mode></intent_mode>"))[0]
                .IntentMode == "tag", "empty intent_mode means tag");
        Check(BotSettings.Parse(Bot("<gemini_apikey>  </gemini_apikey>"))[0]
                .GeminiApikey == null, "blank api key means unset");
        Check(BotSettings.Parse(Bot(first: " Alpha "))[0].Firstname == "Alpha",
            "firstname is trimmed");
    }

    // dances: 非オブジェクトは例外、要素不足・時間不正は捨てる
    static void TestDancesValidation() {
        bool threw = false;
        try { BotData.ParseDances("[]"); } catch { threw = true; }
        Check(threw, "non-object dances root should throw");
        var dances = BotData.ParseDances(
            "{ \"ok\": [\"a\", \"b\", \"1000\"],"
            + " \"short\": [\"a\"],"
            + " \"badtime\": [\"a\", \"b\", \"x\"] }");
        Check(dances.Count == 1 && dances.ContainsKey("ok"),
            "invalid dance entries should be dropped");
    }

    // prompt.txt: キャッシュされ、消えたら汎用へ戻る
    static void TestPromptCacheAndDeletion() {
        string dir = Path.Combine(Path.GetTempPath(),
            "2ndbot-configgate-test-" + Guid.NewGuid().ToString("N"));
        try {
            var data = new BotData("Alpha", "Resident", dir);
            File.WriteAllText(data.PromptPath, "custom {name}");
            Check(data.LoadPrompt("Alpha").Contains("custom Alpha"),
                "custom prompt loaded");
            File.Delete(data.PromptPath);
            Check(!data.LoadPrompt("Alpha").Contains("custom"),
                "deleted prompt should fall back to generic");
        } finally {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
