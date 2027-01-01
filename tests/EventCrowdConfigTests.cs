using SecondBot.Client;

// イベント混雑検知の全体設定 (event-crowd.json) のテスト。
// 公開版既定は完全オフで、プリセット以外の数値指定は受け付けず、
// 壊れた設定ではオフに倒れることを確認する。
public class EventCrowdConfigTests {
    [Fact]
    public void DefaultsAreOffNormal() {
        var c = EventCrowdConfig.FromJson("{}");
        Assert.Equal(EventCrowdMode.Off, c.Mode);
        Assert.Equal(EventCrowdSensitivity.Normal, c.Sensitivity);
        Assert.Equal(8, c.Thresholds.EnterCount);
        Assert.Equal(4, c.Thresholds.EnterRise);
        Assert.Equal(4, c.Thresholds.ExitCount);
    }

    [Fact]
    public void ParsesModeAndSensitivity() {
        var c = EventCrowdConfig.FromJson(
            "{\"mode\":\"shadow\",\"sensitivity\":\"loose\"}");
        Assert.Equal(EventCrowdMode.Shadow, c.Mode);
        Assert.Equal(EventCrowdSensitivity.Loose, c.Sensitivity);
        Assert.Equal(10, c.Thresholds.EnterCount);
        Assert.Equal(5, c.Thresholds.EnterRise);

        var s = EventCrowdConfig.FromJson(
            "{\"mode\":\"on\",\"sensitivity\":\"sensitive\"}");
        Assert.Equal(EventCrowdMode.On, s.Mode);
        Assert.Equal(6, s.Thresholds.EnterCount);
        Assert.Equal(3, s.Thresholds.EnterRise);
        Assert.Equal(3, s.Thresholds.ExitCount);
    }

    [Fact]
    public void UnknownValuesFallBackToSafeDefaults() {
        // 知らない mode はオフ、知らない感度はふつうに倒す
        var c = EventCrowdConfig.FromJson(
            "{\"mode\":\"yes\",\"sensitivity\":\"extreme\"}");
        Assert.Equal(EventCrowdMode.Off, c.Mode);
        Assert.Equal(EventCrowdSensitivity.Normal, c.Sensitivity);
    }

    [Fact]
    public void LegacyNotifyOwnerKeyIsIgnored() {
        // オーナー通知は廃止済み (2027-01-01 つな判断)。旧設定に
        // notifyOwner が残っていても無視され、他の項目は通常どおり読む
        var c = EventCrowdConfig.FromJson(
            "{\"mode\":\"on\",\"notifyOwner\":true}");
        Assert.Equal(EventCrowdMode.On, c.Mode);
    }

    [Fact]
    public void RawNumbersAreNotAccepted() {
        // 数値の直接指定は受け付けない (プリセット方式)
        var c = EventCrowdConfig.FromJson(
            "{\"mode\":\"on\",\"enterCount\":1,\"enterRise\":1}");
        Assert.Equal(8, c.Thresholds.EnterCount);
        Assert.Equal(4, c.Thresholds.EnterRise);
    }

    [Fact]
    public void BrokenJsonThrowsSoStoreCanDisable() {
        Assert.ThrowsAny<System.Exception>(() => EventCrowdConfig.FromJson("{not json"));
        Assert.ThrowsAny<System.Exception>(() => EventCrowdConfig.FromJson("[1,2]"));
    }

    [Fact]
    public void OverridePhraseMatchesOnlyExplicitPhrases() {
        Assert.True(MyApplication.IsEventCrowdOverridePhrase("イベントじゃないよ"));
        Assert.True(MyApplication.IsEventCrowdOverridePhrase("イベントではないです"));
        Assert.True(MyApplication.IsEventCrowdOverridePhrase("not an event"));
        Assert.False(MyApplication.IsEventCrowdOverridePhrase("イベントだね"));
        Assert.False(MyApplication.IsEventCrowdOverridePhrase(""));
        Assert.False(MyApplication.IsEventCrowdOverridePhrase(null));
    }
}
