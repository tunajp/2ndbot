// xUnit の入口。既存テスト本体はそのまま使い、ここで1件ずつ実行できる形にする。
// 環境依存のもの (実ネットワークのループバック等) は Category=Integration とし、
// 通常の門番 (dotnet run --project tests/2ndbot.Tests.csproj -- -trait- "Category=Integration") からは外す。
public class UnitTests {
    [Fact]
    public void BotSettings() => BotSettingsTests.Run();

    [Fact]
    public void OwnerName() {
        // 大文字小文字違い・前後空白は同一人物として扱う。
        Assert.True(SecondBot.Client.MyApplication.IsOwnerName("Taro Resident", "taro resident"));
        Assert.True(SecondBot.Client.MyApplication.IsOwnerName("taro resident", " Taro Resident "));
        Assert.False(SecondBot.Client.MyApplication.IsOwnerName("Hanako Resident", "Taro Resident"));
        Assert.False(SecondBot.Client.MyApplication.IsOwnerName("", "Taro Resident"));
        Assert.False(SecondBot.Client.MyApplication.IsOwnerName("Taro Resident", ""));
        Assert.False(SecondBot.Client.MyApplication.IsOwnerName(null, null));
    }

    [Fact]
    public void SetupLanguage() {
        Assert.Equal("ja", SecondBot.Client.SetupWizard.NormalizeLanguage(""));
        Assert.Equal("ja", SecondBot.Client.SetupWizard.NormalizeLanguage(null));
        Assert.Equal("ja", SecondBot.Client.SetupWizard.NormalizeLanguage("ja"));
        Assert.Equal("en", SecondBot.Client.SetupWizard.NormalizeLanguage("en"));
        Assert.Equal("en", SecondBot.Client.SetupWizard.NormalizeLanguage(" English "));
        Assert.True(SecondBot.Client.SetupWizard.SampleFiles("en").ContainsKey("prompt_sample.en.txt"));
        Assert.True(SecondBot.Client.SetupWizard.SampleFiles("ja").ContainsKey("prompt_sample.txt"));
    }

    [Fact]
    public void NicknameMatching() {
        // 日本語の呼び名だけ設定していても、firstname・フルネームで呼べる。
        var names = SecondBot.Client.BotConfig.BuildNicknameList(
            "Tuna", "Tachikawa", new[] { "立川君" });
        Assert.True(SecondBot.Client.MyApplication.ContainsNickname("tuna manual", names));
        Assert.True(SecondBot.Client.MyApplication.ContainsNickname("Tuna, hello!", names));
        Assert.True(SecondBot.Client.MyApplication.ContainsNickname("hey TUNA TACHIKAWA", names));
        Assert.False(SecondBot.Client.MyApplication.ContainsNickname("hello there", names));
        Assert.False(SecondBot.Client.MyApplication.ContainsNickname("tunafish manual", names));

        // ウィザードの複数呼び名 (カンマ区切り・重複除去)
        var parsed = SecondBot.Client.SetupWizard.ParseNicknames(
            "立川君", "たちかわ, tachikawa ,立川君,,");
        Assert.Equal(new[] { "立川君", "たちかわ", "tachikawa" }, parsed);
        Assert.Equal(new[] { "nick" },
            SecondBot.Client.SetupWizard.ParseNicknames("nick", ""));
    }

    [Fact]
    public void RandomSpeech() => RandomSpeechTests.Run();

    [Fact]
    public void Lang() => LangTests.Run();

    [Fact]
    public void NotecardLanguage() => NotecardLanguageTests.Run();

    [Fact]
    public void NameMemory() => NameMemoryTests.Run();

    [Fact]
    public void TopicNudge() => TopicNudgeTests.Run();

    [Fact]
    public void RepeatQuestion() => RepeatQuestionTests.Run();

    [Fact]
    public void PraiseReaction() => PraiseReactionTests.Run();

    [Fact]
    public void SharedMemory() => CoreTests.RunSharedMemory();

    [Fact]
    public void Patrol() => CoreTests.RunPatrol();

    [Fact]
    public async Task VoiceTranscription() => await VoiceTranscriptionTests.RunAsync();

    [Fact]
    public async Task VoiceBackchannel() =>
        await BackchannelTests.RunAsync(VoiceTranscriptionTests.MakeWav());

    [Fact]
    public async Task VoiceReply() => await VoiceReplyTests.RunAsync();

    [Fact]
    public async Task VoiceMixer() => await VoiceMixerTests.RunAsync();

    [Fact]
    public void AppVersionFormat() {
        // 版は csproj の <Version> から読む。形式が X.Y.Z で、ハッシュ等が混ざらないこと。
        Assert.Matches(@"^\d+\.\d+\.\d+$", SecondBot.Client.AppVersion.Version);
        Assert.Equal(1, SecondBot.Client.AppVersion.DataVersion);
    }

    [Fact]
    public void SampleFilesParse() {
        // 同梱サンプルが壊れたJSON/XMLになっていないこと。
        // 実行ファイルの場所から上へ辿ってリポジトリのルートを探す。
        string? dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "friends_sample.json")))
            dir = Directory.GetParent(dir)?.FullName;
        Assert.NotNull(dir);
        foreach (string name in new[] {
                "friends_sample.json", "patrol_sample.json", "dances_sample.json",
                "gestures_sample.json", "random-speech_sample.json",
                "security_sample.json" }) {
            using var doc = System.Text.Json.JsonDocument.Parse(
                File.ReadAllText(Path.Combine(dir!, name)));
        }
        System.Xml.Linq.XDocument.Load(Path.Combine(dir!, "settings_sample.xml"));
        // friends サンプルは FriendEntry として読める形であること
        var friends = System.Text.Json.JsonSerializer.Deserialize<
            List<SecondBot.Client.FriendEntry>>(
            File.ReadAllText(Path.Combine(dir!, "friends_sample.json")));
        Assert.NotNull(friends);
        Assert.All(friends!, f => Assert.False(string.IsNullOrEmpty(f.Name)));
    }

    [Fact]
    public void SecuritySettings() {
        // 既定値: オーナー・仲いい人は全部可、それ以外全部不可
        var defaults = new SecondBot.Client.SecuritySettings();
        foreach (SecondBot.Client.SecurityAction action in Enum.GetValues<SecondBot.Client.SecurityAction>()) {
            Assert.True(defaults.IsAllowed(SecondBot.Client.SecurityTier.Owner, action));
            Assert.False(defaults.IsAllowed(SecondBot.Client.SecurityTier.Other, action));
            Assert.True(defaults.IsAllowed(SecondBot.Client.SecurityTier.Friend, action));
        }
        // 部分指定: 書いた項目だけ変わり、他は既定値のまま
        var custom = SecondBot.Client.SecuritySettings.FromJson(
            "{\"others\":{\"friendRequest\":true},\"friends\":{\"teleportRequest\":false}}");
        Assert.True(custom.IsAllowed(SecondBot.Client.SecurityTier.Other, SecondBot.Client.SecurityAction.FriendRequest));
        Assert.False(custom.IsAllowed(SecondBot.Client.SecurityTier.Other, SecondBot.Client.SecurityAction.TeleportRequest));
        Assert.False(custom.IsAllowed(SecondBot.Client.SecurityTier.Friend, SecondBot.Client.SecurityAction.TeleportRequest));
        Assert.True(custom.IsAllowed(SecondBot.Client.SecurityTier.Friend, SecondBot.Client.SecurityAction.InventoryOffer));
        // オーナーは設定でOFFにできない
        var ownerOff = SecondBot.Client.SecuritySettings.FromJson(
            "{\"friends\":{\"friendRequest\":false},\"others\":{\"friendRequest\":false}}");
        Assert.True(ownerOff.IsAllowed(SecondBot.Client.SecurityTier.Owner, SecondBot.Client.SecurityAction.FriendRequest));
        // 壊れたJSONは例外 (ストア側で前設定保持・初回は既定値)
        Assert.ThrowsAny<Exception>(() => SecondBot.Client.SecuritySettings.FromJson("{broken"));
        // ストア: ファイル無しは既定値、書けば反映、壊せば前保持
        string dir = Path.Combine(Path.GetTempPath(),
            "2ndbot-security-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            string path = Path.Combine(dir, "security.json");
            var store = new SecondBot.Client.SecuritySettingsStore(path);
            Assert.False(store.Current.IsAllowed(
                SecondBot.Client.SecurityTier.Other, SecondBot.Client.SecurityAction.FriendRequest));
            File.WriteAllText(path, "{\"others\":{\"friendRequest\":true}}");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));
            Assert.True(store.Current.IsAllowed(
                SecondBot.Client.SecurityTier.Other, SecondBot.Client.SecurityAction.FriendRequest));
            File.WriteAllText(path, "{broken");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(4));
            Assert.True(store.Current.IsAllowed(
                SecondBot.Client.SecurityTier.Other, SecondBot.Client.SecurityAction.FriendRequest));
        } finally {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task VoiceTransportLoopback() => await VoiceTransportTests.RunAsync();
}
