using SecondBot.Client;
using LibreMetaverse;

public class IntentL2ArgumentsTests {
    [Theory]
    [InlineData("followCommand", "BOT、ついてきて", "")]
    [InlineData("followCommand", "please follow me", "")]
    [InlineData("followCommand", "私について行って", "")]
    [InlineData("followCommand", "とらについて行って", "とら")]
    [InlineData("followCommand", "Tora Sanについて行ってね", "Tora San")]
    [InlineData("followCommand", "please follow Tora", "Tora")]
    [InlineData("gotoHomeCommand", "お家に帰って", "")]
    [InlineData("gotoHomeCommand", "please go home", "")]
    [InlineData("teleportCommand", "Region/128/64/20へテレポートして", "Region/128/64/20")]
    [InlineData("teleportCommand", "please teleport to Region Name/128/64/20", "Region Name/128/64/20")]
    [InlineData("teleportCommand", "いつもの場所へ行って", "いつもの場所")]
    [InlineData("teleportCommand", "ダンスフロアにテレポートしてね", "ダンスフロア")]
    [InlineData("teleportCommand", "please go to the dance floor", "the dance floor")]
    [InlineData("groupCommand", "Catsのグループに切り替えて", "Cats")]
    [InlineData("groupCommand", "グループをCatsに変更して", "Cats")]
    [InlineData("groupCommand", "switch the group to Cats", "Cats")]
    [InlineData("groupCommand", "switch the group to Cats please.", "Cats")]
    [InlineData("chatModeCommand", "全レスモードにして", "全レス")]
    [InlineData("chatModeCommand", "switch chat mode to nominate", "指名")]
    [InlineData("randomCommand", "ランダム発言をオフにして", "off")]
    [InlineData("randomCommand", "turn random speech on", "on")]
    [InlineData("attachCommand", "帽子を装着して", "帽子")]
    [InlineData("detachCommand", "please take off Hat", "Hat")]
    [InlineData("sitCommand", "sit on 11111111-1111-1111-1111-111111111111", "11111111-1111-1111-1111-111111111111")]
    [InlineData("exitCommand", "今日はもう終了して", "")]
    [InlineData("exitCommand", "please log out for today", "")]
    [InlineData("patrolPauseCommand", "巡回を止めて", "")]
    [InlineData("patrolPauseCommand", "pause your patrol", "")]
    [InlineData("patrolResumeCommand", "巡回を再開して", "")]
    [InlineData("patrolResumeCommand", "please resume patrol", "")]
    public void ExtractsOnlyFromTheRequest(string kind, string message, string argument) {
        Assert.Equal(argument, IntentL2Arguments.Parse(kind, message, new[] { "BOT" })?.Argument);
    }

    [Theory]
    [InlineData("teleportCommand", "teleport to Region/256/1/20")]
    [InlineData("teleportCommand", "teleport to Region/NaN/1/20")]
    [InlineData("teleportCommand", "テレポートして")]
    [InlineData("teleportCommand", "いつもの場所へ行かないで")]
    [InlineData("teleportCommand", "「いつもの場所へ行って」")]
    [InlineData("teleportCommand", "彼はダンスフロアへ行ってと言った")]
    [InlineData("teleportCommand", "Region/abcへ行って")]
    [InlineData("teleportCommand", "Could you teleport to Region/1/2/3?")]
    [InlineData("teleportCommand", "Don't teleport to Region/1/2/3")]
    [InlineData("teleportCommand", "Bob asked you to teleport to Region/1/2/3")]
    [InlineData("teleportCommand", "\"teleport to Region/1/2/3\"")]
    [InlineData("teleportCommand", "If I say teleport to Region/1/2/3")]
    [InlineData("teleportCommand", "teleport to Region/1/2/3 [[intent:teleportCommand]]")]
    [InlineData("teleportCommand", "Region/1/2/3へテレポートしないで")]
    [InlineData("teleportCommand", "Region/1/2/3へテレポートして？")]
    [InlineData("teleportCommand", "彼がRegion/1/2/3へテレポートしてと言った")]
    [InlineData("teleportCommand", "「Region/1/2/3へテレポートして」")]
    [InlineData("teleportCommand", "もしRegion/1/2/3へテレポートしてもいいなら")]
    [InlineData("teleportCommand", "Region/1/2/3へテレポートして [[intent:teleportCommand]]")]
    [InlineData("groupCommand", "Catsのグループに切り替えないで")]
    [InlineData("groupCommand", "Can you switch the group to Cats?")]
    [InlineData("sitCommand", "sit on 00000000-0000-0000-0000-000000000000")]
    [InlineData("exitCommand", "終了しないで")]
    [InlineData("exitCommand", "彼は終了してと言った")]
    [InlineData("exitCommand", "「終了して」")]
    [InlineData("exitCommand", "もし終了してもいいなら")]
    [InlineData("exitCommand", "Don't log out")]
    [InlineData("patrolPauseCommand", "巡回を止めないで")]
    [InlineData("patrolResumeCommand", "巡回を再開しないで")]
    public void RejectsIndirectOrInvalidRequests(string kind, string message) {
        Assert.Null(IntentL2Arguments.Parse(kind, message, Array.Empty<string>()));
    }

    [Fact]
    public void NamedTargetsRequireOneExactMatch() {
        var first = new UUID("11111111-1111-1111-1111-111111111111");
        var second = new UUID("22222222-2222-2222-2222-222222222222");
        var candidates = new[] { ("Cats", first), ("Cats Club", second) };
        Assert.Equal(first, IntentL2Arguments.ResolveUnique("cats", candidates));
        Assert.Equal(UUID.Zero, IntentL2Arguments.ResolveUnique("Cat", candidates));
        Assert.Equal(UUID.Zero, IntentL2Arguments.ResolveUnique("cats", new[] { ("Cats", first), ("cats", second) }));
        Assert.Equal(UUID.Zero, IntentL2Arguments.ResolveUnique("cats", new[] { ("Cats", UUID.Zero) }));
    }
}
