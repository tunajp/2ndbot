using LibreMetaverse;
using SecondBot.Client;

internal static class ProactiveGreetTests {
    static void AssertTrue(bool condition, string message) {
        if (!condition) throw new Exception(message);
    }

    public static void Run() {
        // 既定は完全オフ、壊れた値は安全側、硬い上限が効く。
        var defaults = GreetConfig.FromJson("{}");
        AssertTrue(defaults.Mode == GreetMode.Off, "default off");
        AssertTrue(!defaults.Anyone, "default known only");
        var clamped = GreetConfig.FromJson(
            "{\"mode\":\"shadow\",\"target\":\"anyone\",\"distanceMeters\":100,"
            + "\"staySeconds\":1,\"globalIntervalMinutes\":1,\"samePersonDays\":0}");
        AssertTrue(clamped.Mode == GreetMode.Shadow, "shadow parsed");
        AssertTrue(clamped.Anyone, "anyone parsed");
        AssertTrue(clamped.DistanceMeters == 12, "distance hard cap");
        AssertTrue(clamped.StaySeconds == 10, "stay minimum");
        AssertTrue(clamped.GlobalIntervalMinutes == 10, "interval minimum");
        AssertTrue(clamped.SamePersonDays == 1, "same person minimum");
        AssertTrue(GreetConfig.FromJson("{\"mode\":\"yes\"}").Mode == GreetMode.Off,
            "unknown mode is off");

        string root = Path.Combine(Path.GetTempPath(),
            "2ndbot-greet-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            var config = new GreetConfig {
                Mode = GreetMode.Shadow, DistanceMeters = 10,
                StaySeconds = 25, GlobalIntervalMinutes = 30, SamePersonDays = 7,
            };
            var history = new GreetHistory(Path.Combine(root, "greet-history.json"));
            var tracker = new ProactiveGreetTracker();
            var known = new GreetCandidate(UUID.Random(), 6, 0, true, false);
            var unknown = new GreetCandidate(UUID.Random(), 5, 0, false, false);
            var sitting = new GreetCandidate(UUID.Random(), 4, 0, true, true);
            DateTime t0 = new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);

            // 滞在不足・知らない人・座っている人は対象外。
            AssertTrue(tracker.Update(t0, new[] { known, unknown, sitting },
                config, null, history) == null, "not yet");
            var decision = tracker.Update(t0.AddSeconds(30),
                new[] { known, unknown, sitting }, config, null, history);
            AssertTrue(decision != null && decision.Value.Candidate.Id == known.Id,
                "known staying person selected");

            // 記録後は同じ人・全体間隔で抑制される。
            history.Record(known.Id, t0.AddSeconds(30));
            tracker.Forget(known.Id);
            AssertTrue(tracker.Update(t0.AddSeconds(60), new[] { known },
                config, null, history) == null, "recent person suppressed");
            var other = new GreetCandidate(UUID.Random(), 6, 0, true, false);
            tracker.Update(t0.AddSeconds(60), new[] { other }, config, null, history);
            AssertTrue(tracker.Update(t0.AddSeconds(120), new[] { other },
                config, null, history) == null, "global interval suppressed");

            // 通りすがり (離れていく) と高さ違いは対象外。
            var passerby = new GreetCandidate(UUID.Random(), 4, 0, true, false);
            tracker.Update(t0.AddHours(2), new[] { passerby }, config, null, history);
            var leaving = passerby with { Distance = 9 };
            AssertTrue(tracker.Update(t0.AddHours(2).AddSeconds(30),
                new[] { leaving }, config, null, history) == null, "leaving suppressed");
            var above = new GreetCandidate(UUID.Random(), 5, 10, true, false);
            tracker.Update(t0.AddHours(3), new[] { above }, config, null, history);
            AssertTrue(tracker.Update(t0.AddHours(3).AddSeconds(30),
                new[] { above }, config, null, history) == null, "height suppressed");

            // 全体抑制と抑制統計。
            AssertTrue(tracker.Update(t0.AddHours(4), new[] { known },
                config, "quiet", history) == null, "blocked suppressed");
            string? stats = tracker.StatsDiagnostic(t0.AddHours(4));
            AssertTrue(stats != null && stats.Contains("quiet="), "stats diagnostic");
            AssertTrue(!stats!.Contains(known.Id.ToString()), "no uuid in stats");

            // 履歴は再読み込みしても残る。
            var reloaded = new GreetHistory(Path.Combine(root, "greet-history.json"));
            AssertTrue(reloaded.RecentlyGreeted(known.Id, t0.AddDays(1), 7),
                "history persisted");
            AssertTrue(!reloaded.RecentlyGreeted(known.Id, t0.AddDays(8), 7),
                "history expires");

            // 壊れた設定ファイルは即オフ。
            string configPath = Path.Combine(root, "greet.json");
            File.WriteAllText(configPath, "{\"mode\":\"on\"}");
            var store = new GreetConfigStore(configPath);
            AssertTrue(store.Current.Mode == GreetMode.On, "store on");
            File.WriteAllText(configPath, "{broken");
            File.SetLastWriteTimeUtc(configPath, DateTime.UtcNow.AddMinutes(1));
            AssertTrue(store.Current.Mode == GreetMode.Off, "broken config is off");
        } finally {
            Directory.Delete(root, true);
        }
    }
}
