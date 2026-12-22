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
    [Trait("Category", "Integration")]
    public async Task VoiceTransportLoopback() => await VoiceTransportTests.RunAsync();
}
