using SecondBot.Client;
using LibreMetaverse;

public class IntentConfirmationTests {
    [Theory]
    [InlineData("はい", ConfirmationResult.Confirmed)]
    [InlineData("Yes!", ConfirmationResult.Confirmed)]
    [InlineData("やめて", ConfirmationResult.Cancelled)]
    [InlineData("cancel", ConfirmationResult.Cancelled)]
    [InlineData("はい、でもやめて", ConfirmationResult.Pending)]
    [InlineData("Did I say yes?", ConfirmationResult.Pending)]
    [InlineData("「はい」と言った", ConfirmationResult.Pending)]
    [InlineData("[[action:stand]]", ConfirmationResult.Pending)]
    internal void OnlyExactResponsesResolve(string text, ConfirmationResult expected) {
        var now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var confirmations = new IntentConfirmation();
        var prepared = new PreparedL2Intent(new IntentL2Request("test", ""), "", UUID.Zero);
        Assert.True(confirmations.SetIfCurrent("a", prepared, 1, true, "tag", 0, now));
        Assert.True(confirmations.ArmIfCurrent("a", prepared, 0));
        Assert.Equal(expected, confirmations.Incoming("a", text, 1, now, false, out _).Result);
        Assert.Equal(ConfirmationResult.None, confirmations.Incoming("a", "yes", 1, now, false, out _).Result);
    }

    [Fact]
    public void ReplacesPerPersonAndExpiresAtDeadline() {
        var now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var confirmations = new IntentConfirmation();
        PreparedL2Intent Prepare(string kind) => new(new IntentL2Request(kind, ""), "", UUID.Zero);
        var first = Prepare("first");
        var second = Prepare("second");
        var other = Prepare("other");
        Assert.True(confirmations.SetIfCurrent("a", first, 1, true, "tag", 0, now));
        Assert.True(confirmations.SetIfCurrent("a", second, 1, true, "tag", 0, now));
        Assert.True(confirmations.ArmIfCurrent("a", second, 0));
        Assert.True(confirmations.SetIfCurrent("b", other, 1, true, "tag", 0, now));
        Assert.True(confirmations.ArmIfCurrent("b", other, 0));
        Assert.Equal(ConfirmationResult.None, confirmations.Incoming("c", "yes", 1, now, false, out _).Result);
        Assert.Equal("second", confirmations.Incoming("a", "yes", 1, now.AddSeconds(89), false, out _).Intent!.Kind);
        Assert.Equal(ConfirmationResult.None, confirmations.Incoming("a", "yes", 1, now, false, out _).Result);
        Assert.Equal(ConfirmationResult.Expired, confirmations.Incoming("b", "yes", 1, now.AddSeconds(90), false, out _).Result);
        Assert.Equal(ConfirmationResult.None, confirmations.Incoming("b", "yes", 1, now, false, out _).Result);
    }

    [Fact]
    public void ReservationCannotBeConfirmedBeforePromptAndStaleResultsCannotReplaceNewerTurns() {
        var now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var confirmations = new IntentConfirmation();
        var prepared = new PreparedL2Intent(new IntentL2Request("groupCommand", "Cats"), "group", UUID.Zero);
        Assert.True(confirmations.SetIfCurrent("a", prepared, 1, true, "tag", 0, now));
        Assert.Equal(ConfirmationResult.Pending, confirmations.Incoming("a", "yes", 1, now, false, out long revision).Result);
        Assert.False(confirmations.ArmIfCurrent("a", prepared, 0));
        Assert.False(confirmations.SetIfCurrent("a", prepared, 1, true, "tag", 0, now));
        Assert.True(confirmations.SetIfCurrent("a", prepared, 1, true, "tag", revision, now));
        Assert.True(confirmations.ArmIfCurrent("a", prepared, revision));
        Assert.Equal(ConfirmationResult.Confirmed, confirmations.Incoming("a", "yes", 1, now, false, out _).Result);
        Assert.Equal(ConfirmationResult.None, confirmations.Incoming("a", "yes", 1, now, false, out _).Result);
    }

    [Fact]
    public void PendingConfirmationsAreIsolatedByPersonAndChannel() {
        var now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var confirmations = new IntentConfirmation();
        var prepared = new PreparedL2Intent(new IntentL2Request("groupCommand", "Cats"), "group", UUID.Zero);
        Assert.True(confirmations.SetIfCurrent("a", prepared, 0, true, "tag", 0, now));
        Assert.True(confirmations.ArmIfCurrent("a", prepared, 0));
        Assert.True(confirmations.SetIfCurrent("b", prepared, 1, true, "decision", 0, now));
        Assert.True(confirmations.ArmIfCurrent("b", prepared, 0));
        Assert.Equal(ConfirmationResult.None, confirmations.Incoming("c", "yes", 0, now, true, out _).Result);
        Assert.Equal(ConfirmationResult.None, confirmations.Incoming("b", "yes", 0, now, true, out _).Result);
        Assert.Equal(ConfirmationResult.Confirmed, confirmations.Incoming("a", "yes", 0, now, true, out _).Result);
        Assert.Equal(ConfirmationResult.Cancelled, confirmations.Incoming("b", "no", 1, now, false, out _).Result);
    }
}
