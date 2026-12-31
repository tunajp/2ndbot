using SecondBot.Client;

// 再起動で忘れる状態の永続化 (issue #213 棚卸し)。
public static class RuntimeStateTests {
    public static void Run() {
        string root = Path.Combine(Path.GetTempPath(),
            "2ndbot-runtime-state-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            var now = new DateTime(2026, 12, 31, 12, 0, 0,
                DateTimeKind.Utc);
            // 巡回停止・トグル・追従等が再起動で戻る
            var store = new RuntimeStateStore(root, now);
            store.Update(d => {
                d.PatrolPaused = true;
                d.RandomChat = false;
                d.GalMoji = true;
                d.ExplicitLoiter = true;
                d.FollowTargetId =
                    "11111111-2222-3333-4444-555555555555";
                d.FollowUntilUtc =
                    RuntimeStateStore.FormatUtc(now.AddHours(12));
                d.SleepyLastUtc = RuntimeStateStore.FormatUtc(now);
            });
            var restarted = new RuntimeStateStore(root, now.AddMinutes(5));
            var snap = restarted.Snapshot();
            Assert.True(snap.PatrolPaused);
            Assert.True(snap.RandomChat == false);
            Assert.True(snap.GalMoji);
            Assert.True(snap.ExplicitLoiter);
            Assert.Equal("11111111-2222-3333-4444-555555555555",
                snap.FollowTargetId);

            // 追従は期限切れで消える
            var later = new RuntimeStateStore(root, now.AddHours(13));
            Assert.Equal("", later.Snapshot().FollowTargetId);

            // 季節挨拶はハッシュで保存され、再起動でも繰り返さない
            var store2 = new RuntimeStateStore(root, now);
            var seasonal = new SeasonalGreeting(store2);
            var newYear = new DateTime(2026, 12, 31, 16, 0, 0,
                DateTimeKind.Utc); // JST 2027-01-01 01:00
            Assert.True(seasonal.TryInstruction(
                newYear, "some-person-key") != null);
            string fileText = File.ReadAllText(
                Path.Combine(root, "runtime-state.json"));
            Assert.False(fileText.Contains("some-person-key"));
            var seasonal2 = new SeasonalGreeting(
                new RuntimeStateStore(root, newYear));
            Assert.True(seasonal2.TryInstruction(
                newYear, "some-person-key") == null);

            // 返信ストリークが再起動で初期値に戻らない
            var limiter = new ReplyRateLimiter(null, now, store2);
            limiter.Commit("partner-key", now, now, 10, 400);
            limiter.Commit("partner-key", now.AddSeconds(20),
                now.AddSeconds(15), 10, 400);
            var limiter2 = new ReplyRateLimiter(null,
                now.AddSeconds(30), new RuntimeStateStore(root, now));
            var plan = limiter2.MakePlan(
                "partner-key", now.AddSeconds(30), 10, 400);
            Assert.True(plan.Streak >= 1);
            Assert.False(File.ReadAllText(
                Path.Combine(root, "runtime-state.json"))
                .Contains("partner-key"));

            // 壊れたファイルは退避して既定値から始める
            File.WriteAllText(
                Path.Combine(root, "runtime-state.json"), "{broken");
            var recovered = new RuntimeStateStore(root, now);
            Assert.False(recovered.Snapshot().PatrolPaused);
            Assert.True(Directory.GetFiles(root, "runtime-state.json.corrupt-*")
                .Length > 0
                || Directory.GetFiles(root, "*.corrupt-*").Length > 0);
        } finally {
            try { Directory.Delete(root, true); } catch { }
        }
    }
}
