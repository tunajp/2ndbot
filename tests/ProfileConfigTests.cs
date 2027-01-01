using LibreMetaverse;
using SecondBot.Client;

// プロフィール管理 (profile.json) のテスト。
// 書いた項目だけが差し替わり、書かない項目は現行値を保持する
// こと、空文字列は「空にする」として区別されること、
// プロフィール画像・パートナー等の指定外項目が保持される
// ことを確認する。
public class ProfileConfigTests {
    [Fact]
    public void EmptyConfigManagesNothing() {
        var c = ProfileConfig.FromJson("{}");
        Assert.Null(c.AboutText);
        Assert.Null(c.ProfileUrl);
        Assert.Null(c.FirstLifeText);
        Assert.False(c.HasPropertiesChange);
        Assert.False(c.HasInterestsChange);
    }

    [Fact]
    public void ParsesSpecifiedFieldsAndIgnoresComments() {
        var c = ProfileConfig.FromJson(
            "{\"_comment\":\"x\",\"aboutText\":\"hello\",\"skillsMask\":7}");
        Assert.Equal("hello", c.AboutText);
        Assert.Equal((uint)7, c.SkillsMask);
        Assert.True(c.HasPropertiesChange);
        Assert.True(c.HasInterestsChange);
    }

    [Fact]
    public void EmptyStringIsAnExplicitValue() {
        // 空文字列は「空にする」であって「書かない=保持」とは別
        var c = ProfileConfig.FromJson("{\"aboutText\":\"\"}");
        Assert.Equal("", c.AboutText);
        Assert.True(c.HasPropertiesChange);
    }

    [Fact]
    public void BrokenJsonThrowsSoStoreCanSkip() {
        Assert.ThrowsAny<System.Exception>(() => ProfileConfig.FromJson("{not json"));
        Assert.ThrowsAny<System.Exception>(() => ProfileConfig.FromJson("[1,2]"));
    }

    [Fact]
    public void ContentHashDependsOnContent() {
        Assert.Equal(ProfileConfig.ContentHash("{\"a\":1}"),
            ProfileConfig.ContentHash("{\"a\":1}"));
        Assert.NotEqual(ProfileConfig.ContentHash("{\"a\":1}"),
            ProfileConfig.ContentHash("{\"a\":2}"));
    }

    private static Avatar.AvatarProperties SampleCurrent() {
        return new Avatar.AvatarProperties {
            AboutText = "old about",
            ProfileURL = "https://old.example/",
            FirstLifeText = "old first life",
            ProfileImage = new UUID("11111111-2222-3333-4444-555555555555"),
            Partner = new UUID("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
            BornOn = "01/01/2000",
        };
    }

    [Fact]
    public void MergeReplacesOnlySpecifiedFields() {
        var config = ProfileConfig.FromJson("{\"aboutText\":\"new about\"}");
        var (merged, changed) = ProfileMerge.MergeProperties(SampleCurrent(), config);
        Assert.Equal("new about", merged.AboutText);
        // 指定外は現行値のまま (画像・パートナー・FirstLife・URL)
        Assert.Equal("https://old.example/", merged.ProfileURL);
        Assert.Equal("old first life", merged.FirstLifeText);
        Assert.Equal(new UUID("11111111-2222-3333-4444-555555555555"), merged.ProfileImage);
        Assert.Equal(new UUID("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"), merged.Partner);
        Assert.Equal(new[] { "aboutText" }, changed);
    }

    [Fact]
    public void MergeWithSameValuesReportsNoChange() {
        var config = ProfileConfig.FromJson("{\"aboutText\":\"old about\"}");
        var (_, changed) = ProfileMerge.MergeProperties(SampleCurrent(), config);
        Assert.Empty(changed);
    }

    [Fact]
    public void MergeCanClearAField() {
        var config = ProfileConfig.FromJson("{\"profileUrl\":\"\"}");
        var (merged, changed) = ProfileMerge.MergeProperties(SampleCurrent(), config);
        Assert.Equal("", merged.ProfileURL);
        Assert.Equal(new[] { "profileUrl" }, changed);
    }

    [Fact]
    public void MergeInterestsReplacesOnlySpecified() {
        var current = new Avatar.Interests {
            LanguagesText = "Japanese",
            SkillsText = "old skills",
            WantToText = "old want",
            SkillsMask = 1,
            WantToMask = 2,
        };
        var config = ProfileConfig.FromJson(
            "{\"skillsText\":\"new skills\",\"wantToMask\":9}");
        var (merged, changed) = ProfileMerge.MergeInterests(current, config);
        Assert.Equal("Japanese", merged.LanguagesText);
        Assert.Equal("new skills", merged.SkillsText);
        Assert.Equal("old want", merged.WantToText);
        Assert.Equal((uint)1, merged.SkillsMask);
        Assert.Equal((uint)9, merged.WantToMask);
        Assert.Equal(new[] { "skillsText", "wantToMask" }, changed);
    }
}
