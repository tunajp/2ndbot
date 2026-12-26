// デプロイでBOTフォルダを引き継ぎ忘れたときに無言で壊れないための警告テスト。
public static class DataSafetyTests {
    public static void Run() {
        string root = Path.Combine(Path.GetTempPath(),
            "2ndbot-data-safety-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        TextWriter original = Console.Out;
        try {
            var captured = new StringWriter();
            Console.SetOut(captured);

            // patrol.json が無い: 警告は1回だけ、巡回先はなし
            var patrol = new SecondBot.Client.Patrol(Path.Combine(root, "patrol.json"));
            var now = new DateTime(2026, 12, 26, 3, 0, 0, DateTimeKind.Utc);
            if (patrol.TargetPlace(now) != null)
                throw new Exception("missing patrol.json should select no place");
            patrol.TargetPlace(now);
            string log = captured.ToString();
            if (CountOccurrences(log, "patrol: WARNING patrol.json not found") != 1)
                throw new Exception("missing patrol.json should warn exactly once: " + log);

            // security.json が無い: 安全な既定値のまま、警告は1回だけ
            var store = new SecondBot.Client.SecuritySettingsStore(
                Path.Combine(root, "security.json"));
            _ = store.Current;
            _ = store.Current;
            log = captured.ToString();
            if (CountOccurrences(log, "security: WARNING security.json not found") != 1)
                throw new Exception("missing security.json should warn exactly once: " + log);

            // 空のBOTフォルダ: inventory と空っぽ警告が出る
            string botDir = Path.Combine(root, "bots", "Example_Resident");
            _ = new SecondBot.Client.BotData("Example", "Resident", botDir);
            log = captured.ToString();
            if (!log.Contains("bot data: inventory for Example_Resident memoryFiles=0"))
                throw new Exception("bot data inventory not logged: " + log);
            if (!log.Contains("bot data: WARNING Example_Resident folder looks empty/new"))
                throw new Exception("empty bot folder warning not logged: " + log);
        } finally {
            Console.SetOut(original);
            Directory.Delete(root, true);
        }
    }

    private static int CountOccurrences(string text, string needle) {
        int count = 0, index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0) {
            count++;
            index += needle.Length;
        }
        return count;
    }
}
