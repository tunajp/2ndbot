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
        Assert.True(SecondBot.Client.SetupWizard.SampleFiles("en").ContainsKey("samples/prompt_sample.en.txt"));
        Assert.True(SecondBot.Client.SetupWizard.SampleFiles("ja").ContainsKey("samples/prompt_sample.txt"));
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
    public void ProactiveGreet() => ProactiveGreetTests.Run();

    [Fact]
    public void WalkMap() => WalkMapTests.Run();

    [Fact]
    public void RepeatQuestion() => RepeatQuestionTests.Run();

    [Fact]
    public void PraiseReaction() => PraiseReactionTests.Run();

    [Fact]
    public void SleepyLateNight() => SleepyLateNightTests.Run();

    [Fact]
    public void SeasonalGreeting() => SeasonalGreetingTests.Run();

    [Fact]
    public void BirthdayMemory() => BirthdayMemoryTests.Run();

    [Fact]
    public void SocialDraft() => SocialDraftTests.Run();

    [Fact]
    public void LoginRetry() => LoginRetryTests.Run();

    [Fact]
    public void EnvironmentDiagnostics() => EnvironmentDiagnosticsTests.Run();

    [Fact]
    public void SkyRemark() => SkyRemarkTests.Run();

    [Fact]
    public void PrimSurveyDiagnostics() => PrimSurveyDiagnosticsTests.Run();

    [Fact]
    public void SitCandidateSelection() => SitCandidateSelectionTests.Run();

    [Fact]
    public void LongTimeNoSee() => LongTimeNoSeeTests.Run();

    [Fact]
    public void TimezoneMemory() => TimezoneMemoryTests.Run();

    [Fact]
    public void SharedMemory() => CoreTests.RunSharedMemory();

    [Fact]
    public void SharedCommandParser() => SharedCommandParserTests.Run();

    [Fact]
    public void Patrol() => CoreTests.RunPatrol();

    [Fact]
    public void DataSafety() => DataSafetyTests.Run();

    [Fact]
    public async Task VoiceTranscription() => await VoiceTranscriptionTests.RunAsync();

    [Fact]
    public async Task VoiceBackchannel() =>
        await BackchannelTests.RunAsync(VoiceTranscriptionTests.MakeWav());

    [Fact]
    public async Task VoiceReply() => await VoiceReplyTests.RunAsync();

    [Fact]
    public async Task VoiceIntent() => await VoiceIntentTests.RunAsync();

    [Fact]
    public async Task VoiceMixer() => await VoiceMixerTests.RunAsync();

    [Fact]
    public void AppVersionFormat() {
        // 版の正は Git タグ。タグちょうど・フォールバックは X.Y.Z、
        // 開発版は X.Y.Z+<コミット数>.g<ハッシュ> (.dirty 付きもあり)。
        Assert.Matches(@"^\d+\.\d+\.\d+(\+(\d+\.g[0-9a-f]{7}(\.dirty)?|dirty))?$",
            SecondBot.Client.AppVersion.Version);
        Assert.Equal(1, SecondBot.Client.AppVersion.DataVersion);
        AppVersionTests.Run();
    }

    [Fact]
    public void SampleFilesParse() {
        // 同梱サンプルが壊れたJSON/XMLになっていないこと。
        // 実行ファイルの場所から上へ辿ってリポジトリのルートを探す。
        string? dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "samples", "friends_sample.json")))
            dir = Directory.GetParent(dir)?.FullName;
        Assert.NotNull(dir);
        foreach (string name in new[] {
                "friends_sample.json", "patrol_sample.json", "dances_sample.json",
                "gestures_sample.json", "random-speech_sample.json",
                "security_sample.json", "social_sample.json",
                "friends_sample.en.json", "patrol_sample.en.json",
                "dances_sample.en.json", "gestures_sample.en.json",
                "random-speech_sample.en.json", "security_sample.en.json",
                "social_sample.en.json" }) {
            using var doc = System.Text.Json.JsonDocument.Parse(
                File.ReadAllText(Path.Combine(dir!, "samples", name)));
        }
        // 設定サンプルは2つともルート <settings> で、実際に読める形であること
        // (issue #198。既存ファイルの <bots> ルートはパーサ側で受け付ける)
        // dir は出力フォルダ (samples のコピー入り) のことがあるので、
        // .settings_sample.xml のあるリポジトリルートまで辿る
        string? root = dir;
        while (root != null && !File.Exists(Path.Combine(root, ".settings_sample.xml")))
            root = Directory.GetParent(root)?.FullName;
        Assert.NotNull(root);
        foreach (string sample in new[] {
                Path.Combine(root!, "samples", "settings_sample.xml"),
                Path.Combine(root!, ".settings_sample.xml") }) {
            var sampleDoc = System.Xml.Linq.XDocument.Load(sample);
            Assert.Equal("settings", sampleDoc.Root!.Name.LocalName);
            Assert.NotEmpty(SecondBot.Client.BotSettings.Parse(
                File.ReadAllText(sample)));
        }
        // friends サンプルは FriendEntry として読める形であること
        var friends = System.Text.Json.JsonSerializer.Deserialize<
            List<SecondBot.Client.FriendEntry>>(
            File.ReadAllText(Path.Combine(dir!, "samples", "friends_sample.json")));
        Assert.NotNull(friends);
        Assert.All(friends!, f => Assert.False(string.IsNullOrEmpty(f.Name)));
        // サンプルの _comment 系キーが設定として誤読されないこと。
        // dances は曲名がキーなので、コメントがダンスにならないこと。
        var dances = SecondBot.Client.BotData.ParseDances(
            File.ReadAllText(Path.Combine(dir!, "samples", "dances_sample.json")));
        Assert.NotEmpty(dances);
        Assert.All(dances.Keys, k => Assert.False(k.StartsWith("_comment")));
        Assert.All(dances.Values, v => Assert.Equal(3, v.Count));
        // security サンプルは既定値どおりに読めること
        var security = SecondBot.Client.SecuritySettings.FromJson(
            File.ReadAllText(Path.Combine(dir!, "samples", "security_sample.json")));
        Assert.True(security.ReplyOnDenyEnabled);
        Assert.True(security.IsAllowed(SecondBot.Client.SecurityTier.Friend,
            SecondBot.Client.SecurityAction.GroupInvitation));
        Assert.False(security.IsAllowed(SecondBot.Client.SecurityTier.Other,
            SecondBot.Client.SecurityAction.TeleportRequest));
        // 英語版サンプルも同じ形で読めること
        var dancesEn = SecondBot.Client.BotData.ParseDances(
            File.ReadAllText(Path.Combine(dir!, "samples", "dances_sample.en.json")));
        Assert.Equal(dances.Count, dancesEn.Count);
        Assert.All(dancesEn.Keys, k => Assert.False(k.StartsWith("_comment")));
        var securityEn = SecondBot.Client.SecuritySettings.FromJson(
            File.ReadAllText(Path.Combine(dir!, "samples", "security_sample.en.json")));
        Assert.True(securityEn.ReplyOnDenyEnabled);
        Assert.True(securityEn.IsAllowed(SecondBot.Client.SecurityTier.Friend,
            SecondBot.Client.SecurityAction.GroupInvitation));
        Assert.False(securityEn.IsAllowed(SecondBot.Client.SecurityTier.Other,
            SecondBot.Client.SecurityAction.TeleportRequest));
        // セットアップの配布先は言語で切り替わること
        Assert.Contains("samples/friends_sample.en.json",
            SecondBot.Client.SetupWizard.SampleFiles("en").Keys);
        Assert.Contains("samples/security_sample.en.json",
            SecondBot.Client.SetupWizard.SampleFiles("en").Keys);
        Assert.Contains("samples/friends_sample.json",
            SecondBot.Client.SetupWizard.SampleFiles("ja").Keys);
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
        // 拒否返信: 既定ON、replyOnDeny=falseでOFF、部分指定でも他は既定
        Assert.True(defaults.ReplyOnDenyEnabled);
        Assert.False(SecondBot.Client.SecuritySettings.FromJson(
            "{\"replyOnDeny\":false}").ReplyOnDenyEnabled);
        Assert.True(SecondBot.Client.SecuritySettings.FromJson(
            "{\"others\":{\"friendRequest\":true}}").ReplyOnDenyEnabled);
        // 拒否返信のレート制限: 同じ相手は10分に1回、別人・時間経過後は可
        var limiter = new SecondBot.Client.SecurityDenyReplyLimiter();
        var t0 = new DateTime(2026, 12, 23, 7, 0, 0, DateTimeKind.Utc);
        Assert.True(limiter.TryAcquire("person-a", t0));
        Assert.False(limiter.TryAcquire("person-a", t0.AddMinutes(1)));
        Assert.False(limiter.TryAcquire("person-a", t0.AddMinutes(9)));
        Assert.True(limiter.TryAcquire("person-b", t0.AddMinutes(1)));
        Assert.True(limiter.TryAcquire("person-a", t0.AddMinutes(10)));
        Assert.False(limiter.TryAcquire("person-a", t0.AddMinutes(11)));
        // 要求文面からの言語推定: 日本語→ja、英字→en、判別不可→null
        Assert.Equal("ja", SecondBot.Client.MyApplication.DetectMessageLanguage("こっち来て"));
        Assert.Equal("en", SecondBot.Client.MyApplication.DetectMessageLanguage("come here"));
        Assert.Null(SecondBot.Client.MyApplication.DetectMessageLanguage(""));
        Assert.Null(SecondBot.Client.MyApplication.DetectMessageLanguage(null));
        Assert.Null(SecondBot.Client.MyApplication.DetectMessageLanguage("123 !!!"));
    }

    [Fact]
    public void ReplyRateLimit() => ReplyRateLimitTests.Run();

    [Fact]
    public void SuppressionLogGate() => SuppressionLogGateTests.Run();

    [Fact]
    public void RuntimeState() => RuntimeStateTests.Run();

    [Fact]
    public void ChatMessageSplitter() => ChatMessageSplitterTests.Run();

    [Fact]
    public void ChatMemoryCorrupt() => ChatMemoryCorruptTests.Run();

    [Fact]
    public void CorruptPersonalJson() => CorruptPersonalJsonTests.Run();

    [Fact]
    public void CorruptSharedJson() => CorruptSharedJsonTests.Run();

    [Fact]
    public void CorruptStateJson() => CorruptStateJsonTests.Run();

    [Fact]
    public void ConfigReloadGate() => ConfigReloadGateTests.Run();

    [Fact]
    public void ConfigLeftovers() => ConfigLeftoversTests.Run();

    [Fact]
    public void ConfigLeftovers2() => ConfigLeftovers2Tests.Run();

    [Fact]
    public void TeleportCommand() => TeleportCommandTests.Run();

    [Fact]
    [Trait("Category", "Integration")]
    public async Task VoiceTransportLoopback() => await VoiceTransportTests.RunAsync();
}
