using SecondBot.Client;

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
        confirmations.Set("a", "test", now);
        Assert.Equal(expected, confirmations.Respond("a", text, now).Result);
    }

    [Fact]
    public void ReplacesPerPersonAndExpiresAtDeadline() {
        var now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var confirmations = new IntentConfirmation();
        confirmations.Set("a", "first", now);
        confirmations.Set("a", "second", now);
        confirmations.Set("b", "other", now);
        Assert.Equal(ConfirmationResult.None, confirmations.Respond("c", "yes", now).Result);
        Assert.Equal("second", confirmations.Respond("a", "yes", now.AddSeconds(89)).Intent!.Kind);
        Assert.Equal(ConfirmationResult.None, confirmations.Respond("a", "yes", now).Result);
        Assert.Equal(ConfirmationResult.Expired, confirmations.Respond("b", "yes", now.AddSeconds(90)).Result);
        Assert.Equal(ConfirmationResult.None, confirmations.Respond("b", "yes", now).Result);
    }
}
