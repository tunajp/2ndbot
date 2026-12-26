using LibreMetaverse;
using SecondBot.Client;
using SecuritySettings = SecondBot.Client.SecuritySettings;

public class IntentSecuritySettingsTests {
    [Fact]
    public void IndividualOverridesTierAndInvalidValuesFailSafely() {
        var settings = SecuritySettings.FromJson("""
            { "intents": {
                "l2": "other", "teleportCommand": "friend",
                "groupCommand": 23, "shootCommand": "other",
                "l2plus": "other", "exitCommand": "friend", "unknown": "other"
            } }
            """);
        bool Allowed(string kind, SecurityTier speaker, int channel = 1, bool addressed = true) =>
            IntentCatalog.Allowed(IntentCatalog.Find(kind)!, speaker, channel, addressed, settings);
        Assert.True(Allowed("followCommand", SecurityTier.Other));
        Assert.False(Allowed("teleportCommand", SecurityTier.Other));
        Assert.True(Allowed("teleportCommand", SecurityTier.Friend));
        Assert.False(Allowed("groupCommand", SecurityTier.Other));
        Assert.False(Allowed("followCommand", SecurityTier.Other, 0, false));
        Assert.False(Allowed("shootCommand", SecurityTier.Other));
        Assert.False(Allowed("shootCommand", SecurityTier.Owner, 0));
        Assert.True(Allowed("shootCommand", SecurityTier.Owner));
        Assert.False(Allowed("exitCommand", SecurityTier.Friend));
    }

    [Fact]
    public void MissingAndMalformedOverrideSectionsPreserveDefaults() {
        foreach (string json in new[] { "{}", """{"intents": 10}""", """{"intents": {"l2":"invalid"}}""" }) {
            var settings = SecuritySettings.FromJson(json);
            Assert.False(IntentCatalog.Allowed(IntentCatalog.Find("followCommand")!, SecurityTier.Other, 1, true, settings));
            Assert.True(IntentCatalog.Allowed(IntentCatalog.Find("followCommand")!, SecurityTier.Friend, 1, true, settings));
        }
    }

    [Theory]
    [InlineData("stand", "standCommand")]
    [InlineData("manual", "manualJaCommand")]
    [InlineData("dance_solo", "danceCommand")]
    public void LegacyAndConversationalAliasesShareOverrides(string conversational, string legacy) {
        foreach (string key in new[] { conversational, legacy }) {
            var settings = SecuritySettings.FromJson("{\"intents\":{\"" + key + "\":\"owner\"}}");
            Assert.False(IntentCatalog.Allowed(IntentCatalog.Find(conversational)!, SecurityTier.Friend, 1, true, settings));
            Assert.False(IntentCatalog.Allowed(IntentCatalog.Find(legacy)!, SecurityTier.Friend, 1, true, settings));
        }
    }

    [Theory]
    [InlineData("on", "gal_on")]
    [InlineData("off", "gal_off")]
    public void GalmojiLegacyCommandUsesMatchingIntentPermission(string argument, string kind) {
        var settings = SecuritySettings.FromJson("{\"intents\":{\"" + kind + "\":\"owner\"}}");
        var match = new LegacyCommandMatch("galmojiCommand", "gal", "gal " + argument, argument);
        Assert.False(IntentCatalog.Allowed(IntentCatalog.LegacyPolicyDefinition(match), SecurityTier.Other, 1, true, settings));
    }

    [Fact]
    public void ReloadRetainsLastValidPermissionsOnMalformedJson() {
        string directory = Path.Combine(Path.GetTempPath(), "intent-security-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "security.json");
        try {
            File.WriteAllText(path, """{"intents":{"l2":"other"}}""");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(-10));
            var store = new SecuritySettingsStore(path);
            var follow = IntentCatalog.Find("followCommand")!;
            Assert.True(IntentCatalog.Allowed(follow, SecurityTier.Other, 1, true, store.Current));
            File.WriteAllText(path, "{invalid");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(-5));
            Assert.True(IntentCatalog.Allowed(follow, SecurityTier.Other, 1, true, store.Current));
            File.WriteAllText(path, """{"intents":{"l2":"friend"}}""");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            Assert.False(IntentCatalog.Allowed(follow, SecurityTier.Other, 1, true, store.Current));
        } finally {
            File.Delete(path);
            Directory.Delete(directory);
        }
    }

    [Fact]
    public void OwnerUuidExcludesNameFallbackWhenConfigured() {
        var owner = new UUID("11111111-1111-1111-1111-111111111111");
        var stranger = new UUID("22222222-2222-2222-2222-222222222222");
        Assert.True(OwnerIdentity.Matches(owner, "Another Name", "Owner Resident", owner));
        Assert.False(OwnerIdentity.Matches(stranger, "Owner Resident", "Owner Resident", owner));
        Assert.True(OwnerIdentity.Matches(stranger, "owner resident", "Owner Resident", null));
        Assert.False(OwnerIdentity.Matches(UUID.Zero, "Owner Resident", "Owner Resident", owner));
    }

    [Theory]
    [InlineData("11111111-1111-1111-1111-111111111111", true)]
    [InlineData("invalid", false)]
    [InlineData("00000000-0000-0000-0000-000000000000", false)]
    [InlineData("", false)]
    public void OwnerUuidParsingFallsBackForInvalidValues(string value, bool expected) {
        string xml = "<settings><bot><firstname>Test</firstname><lastname>Resident</lastname>"
            + "<password>dummy</password><nickname>Test</nickname><owner>Owner Resident</owner>"
            + "<owner_uuid>" + value + "</owner_uuid></bot></settings>";
        Assert.Equal(expected, BotSettings.Parse(xml)[0].OwnerUuid.HasValue);
    }
}
