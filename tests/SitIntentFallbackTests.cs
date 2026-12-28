using SecondBot.Client;

public class SitIntentFallbackTests {
    private static readonly string[] names = { "立川君", "立川" };

    [Theory]
    // 位置・席の指定は候補選択のある sitCommand へ倒す
    [InlineData("立川君ボクの横の椅子に座って", "sitCommand")]
    [InlineData("右隣の椅子に座れない？", "sitCommand")]
    [InlineData("左隣に座って", "sitCommand")]
    [InlineData("隣に座って", "sitCommand")]
    [InlineData("立川君近くに座って", "sitCommand")]
    [InlineData("そばに座って", "sitCommand")]
    [InlineData("手前の椅子に座って", "sitCommand")]
    [InlineData("sit near me", "sitCommand")]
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

    [Theory]
    // 立つ/降りるのタグ漏れ受け皿 (実地 2026-12-28「立川君立って」)
    [InlineData("立川君立って")]
    [InlineData("立って")]
    [InlineData("立ち上がって")]
    [InlineData("降りて")]
    [InlineData("ダンスパッドから降りて")]
    [InlineData("立川君、立とうか")]
    [InlineData("stand up")]
    [InlineData("please get off the dance pad")]
    public void ClassifiesStandRequests(string message) {
        Assert.Equal("stand",
            StandIntentFallback.Classify(message, names).Kind);
    }

    [Theory]
    // 否定・過去・引用・仮定・他者宛ては拾わない
    [InlineData("立たないで")]
    [InlineData("降りないで")]
    [InlineData("昨日立ってくれたね")]
    [InlineData("もう立ったよ")]
    [InlineData("立ってるよ")]
    [InlineData("「立って」って言ったのに")]
    [InlineData("もし終わったら立って")]
    [InlineData("みんな立って")]
    [InlineData("don't stand up")]
    [InlineData("今日はいい天気だね")]
    public void ExcludesStandNonRequests(string message) {
        Assert.Null(StandIntentFallback.Classify(message, names).Kind);
    }

    [Theory]
    // 位置指定があるのに rest / sit_chair タグが付いたら sitCommand へ
    // 一方向に寄せる。通常の休む誘いは壊さない。
    [InlineData("rest", "立川君近くに座って", "sitCommand")]
    [InlineData("sit_chair", "そばに座って", "sitCommand")]
    [InlineData("rest", "手前の椅子に座って", "sitCommand")]
    [InlineData("rest", "座って休もう", "rest")]
    [InlineData("rest", "一緒に座ろう", "rest")]
    [InlineData("rest", "疲れたから座ろうか", "rest")]
    [InlineData("sit_chair", "座って", "sit_chair")]
    [InlineData("rest", "近くに座らないで", "rest")]
    [InlineData("sitCommand", "近くに座って", "sitCommand")]
    [InlineData("dance_solo", "近くに座って", "dance_solo")]
    public void CorrectsMisTaggedSitIntents(string current, string message,
            string expected) {
        Assert.Equal(expected,
            SitIntentFallback.CorrectKind(current, message, names, out _));
    }


    [Fact]
    public void HonorificAfterShortNicknameIsAddressingNotOtherPerson() {
        // 実環境の呼び名が「立川」だけでも「立川君立って」を拾う
        // (2026-12-28実地: 名前剥がし後に「君立って」が残り
        // 他者宛て除外に当たって漏れた)。
        string[] shortNames = { "立川" };
        Assert.Equal("stand",
            StandIntentFallback.Classify("立川君立って", shortNames).Kind);
        Assert.Equal("stand",
            StandIntentFallback.Classify("立川さん立って", shortNames).Kind);
        Assert.Equal("stand",
            StandIntentFallback.Classify("立川ちゃん降りて", shortNames).Kind);
        Assert.Equal("sitCommand",
            SitIntentFallback.Classify("立川君左の椅子に座って", shortNames).Kind);
        Assert.Equal("sitCommand",
            SitIntentFallback.Classify("立川君近くに座って", shortNames).Kind);
        Assert.Equal("sitCommand", SitIntentFallback.CorrectKind(
            "rest", "立川君近くに座って", shortNames, out _));
        Assert.Equal("link",
            LinkIntentFallback.Classify("立川君リンク出せる？", shortNames).Kind);
        Assert.Equal("patrolPauseCommand",
            PatrolTeleportIntentFallback.Classify(
                "立川君巡回を止めて", shortNames).Kind);
        Assert.Equal("立って",
            BotAddressing.StripLeadingName("立川君立って", shortNames));
        // 他者宛て除外は壊さない。
        Assert.Null(StandIntentFallback.Classify("みんな立って", shortNames).Kind);
        Assert.Null(StandIntentFallback.Classify("花子さん立って", shortNames).Kind);
        Assert.Null(SitIntentFallback.Classify("みんな座って", shortNames).Kind);
        Assert.Null(SitIntentFallback.Classify("花子さん座って", shortNames).Kind);
    }

    [Fact]
    public void ReplySuppressionCoversSitAndConfirmationIntents() {
        Assert.True(IntentCatalog.ShouldSuppressReply("sitCommand"));
        Assert.True(IntentCatalog.ShouldSuppressReply("rest"));
        Assert.True(IntentCatalog.ShouldSuppressReply("sit_chair"));
        Assert.True(IntentCatalog.ShouldSuppressReply("patrolPauseCommand"));
        Assert.True(IntentCatalog.ShouldSuppressReply("teleportCommand"));
        Assert.False(IntentCatalog.ShouldSuppressReply("dance_solo"));
        Assert.False(IntentCatalog.ShouldSuppressReply("where"));
        Assert.False(IntentCatalog.ShouldSuppressReply(null));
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
        // 公開発の聞き返しは同一人のIM回答も受ける。
        store.Set("person", Pending(0), now);
        var (_, answer2, reason2) = store.Incoming(
            "person", "右の椅子がいいな", 1, now.AddSeconds(10));
        Assert.Equal(SitClarifyAnswer.Direction, answer2);
        Assert.Equal("direction", reason2);
        // IM発への公開回答は受けない。
        store.Set("person", Pending(1), now);
        var (_, answer3, reason3) = store.Incoming(
            "person", "右の椅子がいいな", 0, now.AddSeconds(10));
        Assert.Equal(SitClarifyAnswer.None, answer3);
        Assert.Equal("channel-changed", reason3);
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
        Assert.Contains("近くに座って", instruction);
        Assert.Contains("右隣の椅子に座れない？", instruction);
        Assert.Contains("席指定なしで休む", instruction);
        Assert.Contains("一般形のみ", instruction);
    }
}
