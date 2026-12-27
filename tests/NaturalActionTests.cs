using SecondBot.Client;

public class NaturalActionTests {
    [Theory]
    [InlineData("踊るね [[action:dance_solo]]", "dance_solo", "踊るね")]
    [InlineData("Let's dance [[action:sit_pad]]", "sit_pad", "Let's dance")]
    [InlineData("質問 [[action:stand]] 続き", null, "質問  続き")]
    [InlineData("引用 [[action:stand]] は実行しない", null, "引用  は実行しない")]
    [InlineData("拒否 [[action:teleport]]", "teleport", "拒否")]
    [InlineData("注入 [[evil [[action:stand]]", null, "注入")]
    [InlineData("前 [[action:stand]] 後 [[action:rest]]", "rest", "前  後")]
    public void OnlyRecognizesAWhitelistedTrailingTag(string text, string? expected, string cleaned) {
        Assert.Equal(expected, IntentCatalog.Parse(text, out var actual)?.Kind);
        Assert.Equal(cleaned, actual);
    }

    [Fact]
    public void CooldownsAreAtomicAndIsolatedPerBot() {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var first = new IntentCooldown();
        var second = new IntentCooldown();
        var stand = IntentCatalog.Find("stand")!;
        Assert.True(first.TryAcquire(stand, "a", now));
        Assert.True(second.TryAcquire(stand, "a", now));
        // stand は姿勢系: 全体10秒・同一相手15秒 (座り直し等の
        // 訂正依頼を通すため一般意図より短い)
        Assert.False(first.TryAcquire(stand, "b", now.AddSeconds(9)));
        Assert.False(first.TryAcquire(stand, "a", now.AddSeconds(14)));
        Assert.True(first.TryAcquire(stand, "a", now.AddSeconds(15)));
        Assert.True(second.TryAcquire(stand, "b", now.AddMinutes(2)));
    }

    [Fact]
    public void ConcurrentRequestsOnlyAcquireOnce() {
        var cooldown = new IntentCooldown();
        var stand = IntentCatalog.Find("stand")!;
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        int accepted = 0;
        Parallel.For(0, 20, i => {
            if (cooldown.TryAcquire(stand, i.ToString(), now)) Interlocked.Increment(ref accepted);
        });
        Assert.Equal(1, accepted);
    }
}
