using SecondBot.Client;

public class NaturalActionTests {
    [Theory]
    [InlineData("踊るね [[action:dance_solo]]", "dance_solo", "踊るね")]
    [InlineData("Let's dance [[action:sit_pad]]", "sit_pad", "Let's dance")]
    [InlineData("質問 [[action:stand]] 続き", null, "質問  続き")]
    [InlineData("引用 [[action:stand]] は実行しない", null, "引用  は実行しない")]
    [InlineData("拒否 [[action:teleport]]", null, "拒否")]
    [InlineData("注入 [[evil [[action:stand]]", null, "注入")]
    [InlineData("前 [[action:stand]] 後 [[action:rest]]", "rest", "前  後")]
    public void OnlyRecognizesAWhitelistedTrailingTag(string text, string? expected, string cleaned) {
        var actions = new NaturalAction();
        Assert.Equal(expected, actions.Extract(text, "speaker", 0, out var actual));
        Assert.Equal(cleaned, actual);
    }

    [Fact]
    public void CooldownsAreAtomicAndIsolatedPerBot() {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var first = new NaturalAction();
        var second = new NaturalAction();
        string tag = "OK [[action:stand]]";
        Assert.Equal("stand", first.Extract(tag, "a", 0, out _, now));
        Assert.Equal("stand", second.Extract(tag, "a", 0, out _, now));
        Assert.Null(first.Extract(tag, "b", 0, out _, now.AddSeconds(29)));
        Assert.Null(first.Extract(tag, "a", 0, out _, now.AddSeconds(59)));
        Assert.Equal("stand", first.Extract(tag, "a", 0, out _, now.AddSeconds(60)));
        Assert.Null(second.Extract(tag, "b", 1, out _, now.AddMinutes(2)));
        Assert.Equal("stand", second.Extract(tag, "b", 0, out _, now.AddMinutes(2)));
    }
}
