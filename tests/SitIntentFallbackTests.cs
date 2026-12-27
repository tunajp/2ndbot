using SecondBot.Client;

public class SitIntentFallbackTests {
    private static readonly string[] names = { "立川君", "立川" };

    [Theory]
    // 位置・席の指定は候補選択のある sitCommand へ倒す
    [InlineData("立川君ボクの横の椅子に座って", "sitCommand")]
    [InlineData("右隣の椅子に座れない？", "sitCommand")]
    [InlineData("左隣に座って", "sitCommand")]
    [InlineData("隣に座って", "sitCommand")]
    [InlineData("あれに座って", "sitCommand")]
    [InlineData("そのソファに座って", "sitCommand")]
    [InlineData("sit on the chair next to me", "sitCommand")]
    [InlineData("sit on my right", "sitCommand")]
    // 席指定なしの休む誘いは rest、一般形は sit_chair
    [InlineData("疲れたから座ろうか", "rest")]
    [InlineData("一緒に座ろう", "rest")]
    [InlineData("椅子に座って", "sitCommand")]
    [InlineData("座って", "sit_chair")]
    [InlineData("sit down", "sit_chair")]
    public void ClassifiesClearSitRequests(string message, string expected) {
        Assert.Equal(expected, SitIntentFallback.Classify(message, names).Kind);
    }

    [Theory]
    // 否定・過去・引用・仮定・他者への誘いは拾わない
    [InlineData("座らないで")]
    [InlineData("昨日座ってくれたね")]
    [InlineData("「座って」って言ったのに")]
    [InlineData("もし疲れたら座って")]
    [InlineData("みんな座って")]
    [InlineData("don't sit there")]
    [InlineData("今日はいい天気だね")]
    public void ExcludesNonRequests(string message) {
        Assert.Null(SitIntentFallback.Classify(message, names).Kind);
    }

    [Fact]
    public void MissedReasonDistinguishesExcludedFromNone() {
        Assert.Equal("excluded", SitIntentFallback.Classify("座らないで", names).Reason);
        Assert.Equal("none", SitIntentFallback.Classify("今日はいい天気だね", names).Reason);
    }

    [Fact]
    public void PostureCooldownIsShorterAndOwnerExempt() {
        var cooldown = new IntentCooldown();
        var rest = IntentCatalog.Find("rest")!;
        var sitChair = IntentCatalog.Find("sit_chair")!;
        var t0 = new DateTime(2026, 12, 27, 1, 0, 0, DateTimeKind.Utc);
        Assert.True(cooldown.TryAcquire(rest, "person-a", t0, SecurityTier.Friend));
        // 実地事例: 31秒後の座り直し依頼は通る (旧: 同一相手60秒でdenied)
        Assert.True(cooldown.TryAcquire(sitChair, "person-a", t0.AddSeconds(31), SecurityTier.Friend));
        // 直後の連打は全体クールダウンで止まる
        Assert.False(cooldown.TryAcquire(rest, "person-b", t0.AddSeconds(33), SecurityTier.Other));
        // オーナーは免除
        Assert.True(cooldown.TryAcquire(rest, "owner", t0.AddSeconds(34), SecurityTier.Owner));
    }

    [Fact]
    public void GeneralCooldownKeepsSafeDefaultAndSettingsOverride() {
        var cooldown = new IntentCooldown();
        var dance = IntentCatalog.Find("dance_solo")!;
        var loiter = IntentCatalog.Find("loiter")!;
        var t0 = new DateTime(2026, 12, 27, 1, 0, 0, DateTimeKind.Utc);
        Assert.True(cooldown.TryAcquire(dance, "person-a", t0, SecurityTier.Other));
        // 一般意図は同一相手60秒が既定のまま
        Assert.False(cooldown.TryAcquire(loiter, "person-a", t0.AddSeconds(31), SecurityTier.Other));
        // 設定で0にすれば同一相手クールダウンは無効 (全体30秒は残る)
        var settings = SecuritySettings.FromJson(
            "{\"intentCooldownSeconds\":0,\"postureCooldownSeconds\":0}");
        Assert.Equal(0, settings.IntentCooldownSecondsValue);
        Assert.Equal(0, settings.PostureCooldownSecondsValue);
        Assert.True(cooldown.TryAcquire(loiter, "person-a", t0.AddSeconds(61),
            SecurityTier.Other, settings));
        // 負値は安全側の既定へ倒す
        var invalid = SecuritySettings.FromJson("{\"intentCooldownSeconds\":-5}");
        Assert.Equal(SecuritySettings.DefaultIntentCooldownSeconds,
            invalid.IntentCooldownSecondsValue);
    }

    [Fact]
    public void InstructionSeparatesSitBoundaries() {
        string instruction = IntentCatalog.Instruction(SecurityTier.Friend, 0, true);
        Assert.Contains("ボクの横の椅子に座って", instruction);
        Assert.Contains("右隣の椅子に座れない？", instruction);
        Assert.Contains("席指定なしで休む", instruction);
        Assert.Contains("一般形のみ", instruction);
    }
}
