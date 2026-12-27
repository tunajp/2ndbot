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

    [Theory]
    [InlineData("ボクの右の椅子がいいな", "Direction")]
    [InlineData("右のやつ", "Direction")]
    [InlineData("the one on the left", "Direction")]
    [InlineData("やめて", "Negative")]
    [InlineData("今日はいい天気だね", "None")]
    [InlineData("それは右の人の言う通りだね、ほんとにそう思うよ", "None")]
    public void ClarifyAnswerClassification(string message, string expected) {
        Assert.Equal(expected, SitClarification.ClassifyAnswer(message, out _).ToString());
    }

    [Fact]
    public void ClarifyPendingExpiresAndChannelMustMatch() {
        var store = new SitClarification();
        var now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        SitClarifyPending Pending(int channel) => new(
            "横の椅子に座って", channel, true, "fallback-pattern", false, 1,
            now + SitClarification.Lifetime);
        store.Set("person", Pending(0), now);
        var (expired, answer, reason) = store.Incoming(
            "person", "右の椅子がいいな", 0, now.AddSeconds(91));
        Assert.NotNull(expired);
        Assert.Equal(SitClarifyAnswer.None, answer);
        Assert.Equal("expired", reason);
        store.Set("person", Pending(0), now);
        var (_, answer2, reason2) = store.Incoming(
            "person", "右の椅子がいいな", 1, now.AddSeconds(10));
        Assert.Equal(SitClarifyAnswer.None, answer2);
        Assert.Equal("channel-changed", reason2);
        // 別話題で破棄され、その後の方向答えは拾わない。
        store.Set("person", Pending(0), now);
        store.Incoming("person", "今日はいい天気だね", 0, now.AddSeconds(5));
        var (gone, _, _) = store.Incoming(
            "person", "右の椅子がいいな", 0, now.AddSeconds(6));
        Assert.Null(gone);
    }

    [Fact]
    public void SeatOrDirectionWithoutSitExpressionIsDiagnosticOnly() {
        Assert.True(SitIntentFallback.HasSeatOrDirection("右の椅子がいいな"));
        Assert.False(SitIntentFallback.HasSeatOrDirection("右の椅子に座って"));
        Assert.False(SitIntentFallback.HasSeatOrDirection("今日はいい天気だね"));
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
