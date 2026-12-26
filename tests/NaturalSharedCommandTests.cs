using SecondBot.Client;

public class NaturalSharedCommandTests {
    [Theory]
    [InlineData("Aliceを私のブラックリストに入れておいてね", SharedCommandParser.Kind.NaturalBlacklistAdd, "Alice", "")]
    [InlineData("Aliceを私のブラックリストから外してね", SharedCommandParser.Kind.NaturalBlacklistRemove, "Alice", "")]
    [InlineData("please add Alice to my blacklist", SharedCommandParser.Kind.NaturalBlacklistAdd, "Alice", "")]
    [InlineData("please remove Alice from my blacklist", SharedCommandParser.Kind.NaturalBlacklistRemove, "Alice", "")]
    [InlineData("みんなへのメモに「明日は休み」って書いておいて", SharedCommandParser.Kind.NaturalNoteAdd, "", "明日は休み")]
    [InlineData("please remember for everyone: meeting tomorrow", SharedCommandParser.Kind.NaturalNoteAdd, "", "meeting tomorrow")]
    internal void ParsesDirectRequests(string text, SharedCommandParser.Kind kind, string name, string body) {
        var parsed = SharedCommandParser.Parse(text, Lang.Load("ja", null));
        Assert.Equal(kind, parsed.Kind);
        Assert.Equal(name, parsed.Name);
        Assert.Equal(body, parsed.Body);
    }

    [Theory]
    [InlineData("Should you please add Alice to my blacklist?")]
    [InlineData("Don't please add Alice to my blacklist")]
    [InlineData("Bob said please add Alice to my blacklist")]
    [InlineData("\"please add Alice to my blacklist\"")]
    [InlineData("If I said please add Alice to my blacklist")]
    [InlineData("みんなへのメモに「明日は休み」って書いておかないで")]
    internal void DoesNotParseIndirectStatements(string text) {
        Assert.Equal(SharedCommandParser.Kind.None, SharedCommandParser.Parse(text, Lang.Load("ja", null)).Kind);
    }
}
