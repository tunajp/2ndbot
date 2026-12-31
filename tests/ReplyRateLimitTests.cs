using SecondBot.Client;

// 返信間隔・往復での伸長・日次上限の判定テスト (issue #138)。
public static class ReplyRateLimitTests {
    public static void Run() {
        var t0 = new DateTime(2026, 12, 23, 0, 0, 0, DateTimeKind.Utc); // JST 09:00

        // 設定の既定値と部分指定・0で無効・負値は既定値へ倒す (issue #200)
        var defaults = new SecuritySettings();
        Assert.Equal(10, defaults.ReplyIntervalSecondsValue);
        Assert.Equal(400, defaults.DailyApiLimitValue);
        var custom = SecuritySettings.FromJson(
            "{\"replyIntervalSeconds\":30,\"dailyApiLimit\":0}");
        Assert.Equal(30, custom.ReplyIntervalSecondsValue);
        Assert.Equal(0, custom.DailyApiLimitValue);
        Assert.Equal(10, SecuritySettings.FromJson(
            "{\"replyIntervalSeconds\":-5}").ReplyIntervalSecondsValue);
        Assert.Equal(400, SecuritySettings.FromJson(
            "{\"dailyApiLimit\":-1}").DailyApiLimitValue);

        // 間隔: 初回は即時、10秒以内の次は残り時間だけ待つ、別人には影響しない
        var limiter = new ReplyRateLimiter();
        Assert.Equal(TimeSpan.Zero, limiter.MakePlan("a", t0, 10, 400).Delay);
        Assert.True(limiter.Commit("a", t0, t0, 10, 400));
        Assert.Equal(TimeSpan.FromSeconds(8),
            limiter.MakePlan("a", t0.AddSeconds(2), 10, 400).Delay);
        Assert.Equal(TimeSpan.Zero, limiter.MakePlan("b", t0.AddSeconds(2), 10, 400).Delay);
        // 間隔0なら制限なし
        Assert.Equal(TimeSpan.Zero, limiter.MakePlan("a", t0.AddSeconds(2), 0, 400).Delay);

        // 即レス往復が続くと間隔が倍々に伸び、上限300秒で止まる
        var bot = new ReplyRateLimiter();
        var at = t0;
        Assert.True(bot.Commit("bot", at, at, 10, 0));
        foreach (int expected in new[] { 10, 20, 40, 80, 160, 300, 300 }) {
            var incoming = at.AddSeconds(2); // 即レス
            var plan = bot.MakePlan("bot", incoming, 10, 0);
            Assert.Equal(TimeSpan.FromSeconds(expected - 2), plan.Delay);
            at = at.AddSeconds(expected);
            Assert.True(bot.Commit("bot", at, incoming, 10, 0));
        }
        // 10分空けばリセットされて即時返信に戻る
        var later = at.AddSeconds(601);
        Assert.Equal(TimeSpan.Zero, bot.MakePlan("bot", later, 10, 0).Delay);
        Assert.True(bot.Commit("bot", later, later, 10, 0));
        Assert.Equal(TimeSpan.FromSeconds(8),
            bot.MakePlan("bot", later.AddSeconds(2), 10, 0).Delay);

        // 人間の普通の会話 (返信から1分以上空く) では間隔が伸びない
        var human = new ReplyRateLimiter();
        at = t0;
        Assert.True(human.Commit("h", at, at, 10, 0));
        for (int i = 0; i < 5; i++) {
            at = at.AddSeconds(60);
            Assert.Equal(TimeSpan.Zero, human.MakePlan("h", at, 10, 0).Delay);
            Assert.True(human.Commit("h", at, at, 10, 0));
        }

        // 日次上限: 到達したら計画でも記録でも止まる。0は無効。
        var daily = new ReplyRateLimiter();
        Assert.True(daily.Commit("a", t0, t0, 0, 2));
        Assert.True(daily.Commit("b", t0, t0, 0, 2));
        Assert.True(daily.MakePlan("c", t0, 0, 2).DailyLimitReached);
        Assert.False(daily.Commit("c", t0, t0, 0, 2));
        Assert.False(daily.TryCountDaily(t0, 2));
        Assert.True(daily.TryCountDaily(t0, 0));
        // JST日付が変わればリセット (UTC 15:00 = JST 翌日0:00)
        var nextDay = new DateTime(2026, 12, 23, 15, 0, 0, DateTimeKind.Utc);
        Assert.False(daily.MakePlan("c", nextDay, 0, 2).DailyLimitReached);
        Assert.Equal(0, daily.DailyCount(nextDay));
        Assert.True(daily.Commit("c", nextDay, nextDay, 0, 2));
        Assert.Equal(1, daily.DailyCount(nextDay));

        // 日次カウントの永続化 (issue #213): 再起動相当で引き継ぐ
        string dir = Path.Combine(Path.GetTempPath(),
            "2ndbot-api-usage-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            string usagePath = Path.Combine(dir, "api-usage.json");
            var first = new ReplyRateLimiter(usagePath, t0);
            Assert.True(first.Commit("a", t0, t0, 0, 3));
            Assert.True(first.TryCountDaily(t0, 3));
            // 保存は日付と回数だけ (個人名・UUID等を含まない)
            string saved = File.ReadAllText(usagePath);
            Assert.True(saved.Contains("\"DateJst\": \"2026-12-23\""));
            Assert.True(saved.Contains("\"Count\": 2"));
            // 再起動相当: 同じ日の分を引き継ぎ、上限まであと1回
            var restarted = new ReplyRateLimiter(usagePath, t0);
            Assert.Equal(2, restarted.DailyCount(t0));
            Assert.True(restarted.Commit("b", t0, t0, 0, 3));
            Assert.True(restarted.MakePlan("c", t0, 0, 3)
                .DailyLimitReached);
            Assert.False(restarted.TryCountDaily(t0, 3));
            // 翌日は引き継がず0から
            var tomorrow = new ReplyRateLimiter(usagePath, nextDay);
            Assert.Equal(0, tomorrow.DailyCount(nextDay));
            Assert.True(tomorrow.Commit("a", nextDay, nextDay, 0, 3));
            Assert.Equal(1, new ReplyRateLimiter(usagePath, nextDay)
                .DailyCount(nextDay));

            // 未来日付の保存分は巻き戻さず保持する (時計の巻き戻り対策)
            File.WriteAllText(usagePath,
                "{\"DateJst\":\"2026-12-25\",\"Count\":7}");
            var future = new ReplyRateLimiter(usagePath, t0);
            Assert.Equal(7, future.DailyCount(t0));
            Assert.True(future.TryCountDaily(t0, 0));
            Assert.Equal(8, future.DailyCount(t0));
            Assert.True(File.ReadAllText(usagePath)
                .Contains("\"DateJst\": \"2026-12-25\""));

            // 壊れたファイルは退避して0から始め、保存で作り直す
            File.WriteAllText(usagePath, "{broken");
            var corrupt = new ReplyRateLimiter(usagePath, t0);
            Assert.Equal(0, corrupt.DailyCount(t0));
            Assert.True(Directory.GetFiles(dir,
                "api-usage.json.corrupt-*").Length >= 1);
            Assert.True(corrupt.Commit("a", t0, t0, 0, 3));
            Assert.Equal(1, new ReplyRateLimiter(usagePath, t0)
                .DailyCount(t0));

            // {} や負数・巨大値は壊れた扱い (0から、上書き消去しない)
            foreach (string bad in new[] {
                    "{}",
                    "{\"DateJst\":\"2026-12-23\",\"Count\":-1}",
                    "{\"DateJst\":\"2026-12-23\",\"Count\":99999999}",
                    "{\"DateJst\":\"not-a-date\",\"Count\":1}",
                }) {
                File.WriteAllText(usagePath, bad);
                var badLimiter = new ReplyRateLimiter(usagePath, t0);
                Assert.Equal(0, badLimiter.DailyCount(t0));
            }

            // 稼働中にファイルを消してもメモリ上の値で作り直す
            File.WriteAllText(usagePath,
                "{\"DateJst\":\"2026-12-23\",\"Count\":2}");
            var running = new ReplyRateLimiter(usagePath, t0);
            File.Delete(usagePath);
            Assert.True(running.TryCountDaily(t0, 0));
            Assert.Equal(3, new ReplyRateLimiter(usagePath, t0)
                .DailyCount(t0));
        } finally {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
