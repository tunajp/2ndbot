using SecondBot.Client;

public class PatrolTeleportFallbackTests {
    private static readonly string[] names = { "立川君", "立川" };

    [Theory]
    [InlineData("巡回を止めて", "patrolPauseCommand")]
    [InlineData("巡回を停止してね", "patrolPauseCommand")]
    [InlineData("立川君、巡回を止めて", "patrolPauseCommand")]
    [InlineData("pause your patrol", "patrolPauseCommand")]
    [InlineData("巡回を再開して", "patrolResumeCommand")]
    [InlineData("巡回を始めて", "patrolResumeCommand")]
    [InlineData("resume your patrol", "patrolResumeCommand")]
    [InlineData("いつもの場所へ行って", "teleportCommand")]
    [InlineData("立川君、いつもの場所へ行って", "teleportCommand")]
    [InlineData("ダンスフロアにテレポートして", "teleportCommand")]
    [InlineData("go to the usual place", "teleportCommand")]
    public void ClassifiesStrictRequests(string message, string expected) {
        Assert.Equal(expected,
            PatrolTeleportIntentFallback.Classify(message, names).Kind);
    }

    [Theory]
    // 否定・過去・引用・仮定・他者への依頼・雑談は拾わない
    [InlineData("巡回を止めないで")]
    [InlineData("巡回を止めたよ")]
    [InlineData("「巡回を止めて」って言ったのに")]
    [InlineData("もし巡回を止めてたら教えて")]
    [InlineData("巡回って何？")]
    [InlineData("いつもの場所へ行ってみたいな")]
    [InlineData("いつもの場所へ行ったよ")]
    [InlineData("今日はいい天気だね")]
    public void ExcludesNonRequests(string message) {
        Assert.Null(PatrolTeleportIntentFallback.Classify(message, names).Kind);
    }

    [Fact]
    public void CoordinateFormIsNotKnownPlace() {
        var result = PatrolTeleportIntentFallback.Classify(
            "Susukino/30/227/24へ行って", names);
        Assert.Null(result.Kind);
        Assert.Equal("location-form", result.Reason);
    }

    [Fact]
    public void MissedReasonsDistinguishWordOnlyFromNone() {
        Assert.Equal("patrol-word-only",
            PatrolTeleportIntentFallback.Classify("巡回って何？", names).Reason);
        Assert.Equal("none",
            PatrolTeleportIntentFallback.Classify("今日はいい天気だね", names).Reason);
    }

    [Fact]
    public void DenialReasonSeparatesNotAddressedAndImOnly() {
        var sit = IntentCatalog.Find("sitCommand")!;
        var patrol = IntentCatalog.Find("patrolResumeCommand")!;
        var teleport = IntentCatalog.Find("teleportCommand")!;
        // 指名なし公開チャットのL2は権限不足ではない
        Assert.Equal("not-addressed", IntentCatalog.DenialReason(
            sit, SecurityTier.Owner, 0, addressed: false));
        Assert.Equal("not-addressed", IntentCatalog.DenialReason(
            teleport, SecurityTier.Friend, 0, addressed: false));
        // 最低権限不足は permission に丸める (基準を明かさない)
        Assert.Equal("permission", IntentCatalog.DenialReason(
            teleport, SecurityTier.Other, 0, addressed: false));
        Assert.Equal("permission", IntentCatalog.DenialReason(
            patrol, SecurityTier.Friend, 1, addressed: true));
        // オーナーのL3公開チャットは im-only、IMなら許可
        Assert.Equal("im-only", IntentCatalog.DenialReason(
            patrol, SecurityTier.Owner, 0, addressed: true));
        Assert.Null(IntentCatalog.DenialReason(
            patrol, SecurityTier.Owner, 1, addressed: true));
        Assert.Null(IntentCatalog.DenialReason(
            sit, SecurityTier.Owner, 0, addressed: true));
    }
}
