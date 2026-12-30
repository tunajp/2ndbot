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
    }
}
