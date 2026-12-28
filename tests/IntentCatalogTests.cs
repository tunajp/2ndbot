using SecondBot.Client;
using LibreMetaverse;

public class IntentCatalogTests {
    [Theory]
    [InlineData(SecurityTier.Other, 0, false, true, true, false, false, false)]
    [InlineData(SecurityTier.Other, 1, true, true, true, false, false, false)]
    [InlineData(SecurityTier.Friend, 0, false, true, true, false, false, false)]
    [InlineData(SecurityTier.Friend, 0, true, true, true, true, false, false)]
    [InlineData(SecurityTier.Friend, 1, true, true, true, true, false, false)]
    [InlineData(SecurityTier.Owner, 0, false, true, true, false, false, false)]
    [InlineData(SecurityTier.Owner, 0, true, true, true, true, false, false)]
    [InlineData(SecurityTier.Owner, 1, true, true, true, true, true, true)]
    public void AppliesPermissionAndChannelMatrix(SecurityTier speaker, int channel, bool addressed,
            bool l0, bool l1, bool l2, bool l2plus, bool l3) {
        bool Allowed(string kind) => IntentCatalog.Allowed(IntentCatalog.Find(kind)!, speaker, channel, addressed);
        Assert.Equal(l0, Allowed("help"));
        Assert.Equal(l1, Allowed("stand"));
        Assert.Equal(l2, Allowed("teleportCommand"));
        Assert.Equal(l2plus, Allowed("shootCommand"));
        Assert.Equal(l3, Allowed("exitCommand"));
        string instruction = IntentCatalog.Instruction(speaker, channel, addressed);
        Assert.Contains("[[intent:stand]]", instruction);
        Assert.Equal(l2, instruction.Contains("[[intent:teleportCommand]]"));
        Assert.DoesNotContain("shootCommand", instruction);
        // L3 は owner・IM のときだけ指示文に入る
        Assert.Equal(l3, instruction.Contains("[[intent:exitCommand]]"));
    }

    [Fact]
    public void InstructionTreatsInvitationsAsRequestsAndForbidsCommandTeaching() {
        string instruction = IntentCatalog.Instruction(SecurityTier.Other, 0, true);
        Assert.Contains("invitation or suggestion where you yourself are the one who would act", instruction);
        Assert.Contains("疲れたから座ろうか", instruction);
        Assert.Contains("Never reply by teaching a command phrasing", instruction);
        Assert.Contains("requests or invitations to someone else", instruction);
        // rest の誘い例が指示に入り、権限のない L2 意図とその例は入らない
        Assert.Contains("座って休もう", instruction);
        Assert.DoesNotContain("teleportCommand", instruction);
        Assert.DoesNotContain("こっち来て", instruction);
    }

    [Fact]
    public void CommandGuideDoesNotTeachCommandPhrasingUnlessExplicitlyAsked() {
        string guide = IdleTalkCommand.BuildCommandGuideInstruction("manual-body");
        Assert.Contains("コマンドの言い方を教えず、自然に受けて実行", guide);
        Assert.Contains("明示的に聞いたときだけ", guide);
        Assert.Contains("manual-body", guide);
        Assert.DoesNotContain("休憩』って言ってみて", guide);
        Assert.DoesNotContain("正しい言い方を1つだけ優しく教えて", guide);
    }

    [Fact]
    public void UnknownAndLegacyCommandsAreNotConversational() {
        Assert.Null(IntentCatalog.Find("teleport"));
        Assert.True(IntentCatalog.Find("teleportCommand")!.Conversational);
        Assert.False(IntentCatalog.Find("shootCommand")!.Conversational);
        Assert.Equal("intent: kind=unknown tier=unknown channel=im source=tag result=denied reason=unknown",
            IntentCatalog.Diagnostic("name-or-uuid-from-model", null, 1, "tag", "denied", "unknown"));
        Assert.Contains("tier=L2+", IntentCatalog.Diagnostic("shootCommand", IntentCatalog.Find("shootCommand"),
            1, "tag", "denied", "permission"));
    }

    [Theory]
    [InlineData("Bot グループ dance", "groupCommand")]
    [InlineData("Bot テレポ Region/128/128/20", "teleportCommand")]
    [InlineData("Bot 友達のグループについて話そう", null)]
    [InlineData("I asked someone to teleport yesterday", null)]
    [InlineData("Bot 踊っていた人がいた", null)]
    [InlineData("Bot dance with my friend yesterday", null)]
    [InlineData("Bot groupthink is interesting", null)]
    public void LegacyCommandsMustStartAtTheCommandPosition(string message, string? expected) {
        var commands = new Dictionary<string, List<string>> {
            ["groupCommand"] = new() { "グループ", "group" },
            ["teleportCommand"] = new() { "テレポ", "teleport" },
            ["danceCommand"] = new() { "踊って", "dance" }
        };
        Assert.Equal(expected, LegacyCommandMatcher.Match(message, new[] { "Bot" }, commands)?.Command);
    }

    [Theory]
    [InlineData("teleport Region/128/128/20", true)]
    [InlineData("teleport Region/NaN/128/20", false)]
    [InlineData("teleport Region/1/2", false)]
    [InlineData("teleport Region/256/2/3", false)]
    public void TeleportCoordinatesMustBeExplicitAndValid(string text, bool expected) {
        var commands = new Dictionary<string, List<string>> {
            ["teleportCommand"] = new() { "teleport" }
        };
        Assert.Equal(expected, LegacyCommandMatcher.ValidArguments(LegacyCommandMatcher.Match(text, Array.Empty<string>(), commands)!));
    }

    [Theory]
    [InlineData("groupCommand", "group", "group MyGroup", "I like the group MyGroup", "friend")]
    [InlineData("teleportCommand", "teleport", "teleport Region/128/128/20", "Can someone teleport Region/128/128/20", "friend")]
    [InlineData("detachCommand", "detach", "detach Hat", "I saw someone detach Hat", "friend")]
    [InlineData("chatModeCommand", "chatmode", "chatmode all", "I mentioned chatmode all", "friend")]
    [InlineData("randomCommand", "random speech", "random speech off", "I discussed random speech off", "friend")]
    [InlineData("channelChatCommand", "channel chat", "channel chat -5 hello", "I mentioned channel chat -5 hello", "owner-im")]
    [InlineData("buttonClickCommand", "button click", "button click -5 0 Yes 11111111-1111-1111-1111-111111111111", "I mentioned button click -5 0 Yes 11111111-1111-1111-1111-111111111111", "owner-im")]
    [InlineData("appearanceCommand", "appearance", "appearance", "I mentioned appearance", "owner-im")]
    [InlineData("shootCommand", "shoot", "shoot", "I mentioned shoot", "owner-im")]
    public void DangerousCommandsAreAnchoredAndIndividuallyRestricted(
            string kind, string keyword, string command, string chat, string permission) {
        var commands = new Dictionary<string, List<string>> { [kind] = new() { keyword } };
        var match = LegacyCommandMatcher.Match(command, Array.Empty<string>(), commands);
        Assert.NotNull(match);
        Assert.True(LegacyCommandMatcher.ValidArguments(match));
        Assert.Null(LegacyCommandMatcher.Match(chat, Array.Empty<string>(), commands));
        var definition = IntentCatalog.Find(kind)!;
        Assert.False(IntentCatalog.Allowed(definition, SecurityTier.Other, 1, true));
        Assert.Equal(permission == "friend", IntentCatalog.Allowed(definition, SecurityTier.Friend, 1, true));
        Assert.Equal(permission == "friend", IntentCatalog.Allowed(definition, SecurityTier.Owner, 0, true));
        Assert.True(IntentCatalog.Allowed(definition, SecurityTier.Owner, 1, true));
    }

    [Theory]
    [InlineData("shootCommand", "shoot", "shoot is a word")]
    [InlineData("shootCommand", "shoot", "shoot?")]
    [InlineData("appearanceCommand", "appearance", "appearance is interesting")]
    [InlineData("groupCommand", "グループ", "グループについて話そう")]
    [InlineData("exitCommand", "exit", "exit strategy")]
    public void DangerousKeywordsAtTheStartDoNotAcceptConversationAsArguments(
            string kind, string keyword, string message) {
        var commands = new Dictionary<string, List<string>> { [kind] = new() { keyword } };
        var match = LegacyCommandMatcher.Match(message, Array.Empty<string>(), commands);
        Assert.NotNull(match);
        Assert.False(LegacyCommandMatcher.ValidArguments(match));
    }

    [Fact]
    public async Task DecisionWinsAndFailureFallsBack() {
        var tag = new IntentCandidate("stand");
        int calls = 0;
        Task<IntentCandidate?> Decide(CancellationToken _) {
            calls++;
            return Task.FromResult<IntentCandidate?>(new IntentCandidate("rest"));
        }
        var disabled = await IntentSelector.SelectAsync(tag, false, Decide, CancellationToken.None);
        Assert.Equal("stand", disabled.Candidate!.Kind);
        Assert.Equal(0, calls);
        var enabled = await IntentSelector.SelectAsync(tag, true, Decide, CancellationToken.None);
        Assert.Equal("rest", enabled.Candidate!.Kind);
        Assert.Equal("decision", enabled.Source);
        Assert.Equal(1, calls);
        var none = await IntentSelector.SelectAsync(tag, true, _ => Task.FromResult<IntentCandidate?>(null), CancellationToken.None);
        Assert.Null(none.Candidate);
        var failed = await IntentSelector.SelectAsync(tag, true,
            _ => Task.FromException<IntentCandidate?>(new HttpRequestException()), CancellationToken.None);
        Assert.Equal("stand", failed.Candidate!.Kind);
        Assert.Equal("fallback", failed.Source);
        var timedOut = await IntentSelector.SelectAsync(tag, true,
            _ => Task.FromException<IntentCandidate?>(new OperationCanceledException()), CancellationToken.None);
        Assert.Equal("stand", timedOut.Candidate!.Kind);
        Assert.Equal("fallback", timedOut.Source);
    }

    [Fact]
    public void MemoryNeutralizesTagsBeforePersistence() {
        string directory = Path.Combine(Path.GetTempPath(), "2ndbot-intent-memory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try {
            var person = new UUID("11111111-1111-1111-1111-111111111111");
            var store = new ChatMemoryStore(directory);
            store.AddTurn(person, "friend", "hello [[intent:stand]]", "okay [[action:rest]]");
            store.CompleteCompaction(person, 0, "summary [[intent:stand]]");
            string saved = File.ReadAllText(Path.Combine(directory, person + ".json"));
            Assert.DoesNotContain("[[", saved);
            var reopened = new ChatMemoryStore(directory);
            Assert.DoesNotContain("[[", reopened.GetTurns(person)[0].User);
            Assert.DoesNotContain("[[", reopened.GetSummary(person));
        } finally {
            Directory.Delete(directory, true);
        }
    }
}
