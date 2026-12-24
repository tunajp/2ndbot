using LibreMetaverse;
using SecondBot.Client;

// 相手のタイムゾーン (issue #145 の続き) のテスト。
public static class TimezoneMemoryTests {
    public static void Run() {
        // UTC 2026-12-24 10:00 (日本時間19:00)
        var utcNow = new DateTime(2026, 12, 24, 10, 0, 0);

        // 明示的なオフセット
        Assert.Equal((60, "UTC+1"), TimezoneParser.Parse("こっちはUTC+1だよ", utcNow));
        Assert.Equal((-300, "UTC-5"), TimezoneParser.Parse("I'm GMT-5", utcNow));
        Assert.Equal((330, "UTC+5:30"), TimezoneParser.Parse("my timezone is UTC+5:30", utcNow));
        Assert.Equal((540, "UTC+9"), TimezoneParser.Parse("UTC + 9 です", utcNow));
        // 範囲外・不正は拾わない
        Assert.Null(TimezoneParser.Parse("UTC+15だよ", utcNow));
        Assert.Null(TimezoneParser.Parse("UTC+1:99だよ", utcNow));

        // 都市名 + 居住の文脈 (固定表、夏時間なし)
        Assert.Equal((0, "ロンドン"), TimezoneParser.Parse("ロンドンに住んでるよ", utcNow));
        Assert.Equal((60, "パリ"), TimezoneParser.Parse("こっちはパリだよ", utcNow));
        Assert.Equal((-480, "los angeles"), TimezoneParser.Parse("I live in Los Angeles", utcNow));
        Assert.Equal((600, "sydney"), TimezoneParser.Parse("I'm in Sydney", utcNow));
        Assert.Equal((330, "デリー"), TimezoneParser.Parse("デリー在住です", utcNow));
        // 旅行・一般的な言及は拾わない
        Assert.Null(TimezoneParser.Parse("ロンドンに旅行したいな", utcNow));
        Assert.Null(TimezoneParser.Parse("東京はいい天気だね", utcNow));
        Assert.Null(TimezoneParser.Parse("I went to London last year", utcNow));

        // 時間帯の申告から推定 (UTC10時で深夜1時相当 → UTC-9)
        Assert.Equal((-540, "UTC-9"), TimezoneParser.Parse("こっちは今深夜だよ", utcNow));
        // UTC10時で朝8時相当 → UTC-2
        Assert.Equal((-120, "UTC-2"), TimezoneParser.Parse("it's morning here", utcNow));
        // 一般的な言い方・日本の話・夜勤は拾わない
        Assert.Null(TimezoneParser.Parse("今日はいい夜だね", utcNow));
        Assert.Null(TimezoneParser.Parse("日本は今深夜だね", utcNow));
        Assert.Null(TimezoneParser.Parse("今は夜勤中だよ", utcNow));
        // 言語だけでは推定しない
        Assert.Null(TimezoneParser.Parse("hello, nice to meet you", utcNow));

        Assert.True(TimezoneParser.IsForgetRequest("タイムゾーンを忘れて"));
        Assert.True(TimezoneParser.IsForgetRequest("please forget my timezone"));
        Assert.False(TimezoneParser.IsForgetRequest("ロンドンに住んでるよ"));

        // オフセット推定の丸め (-12〜+14)
        Assert.Equal(840, TimezoneParser.EstimateOffset(new DateTime(2026, 1, 1, 0, 0, 0), 14));
        Assert.Equal(-720, TimezoneParser.EstimateOffset(new DateTime(2026, 1, 1, 12, 0, 0), 0));
        Assert.Equal(540, TimezoneParser.EstimateOffset(new DateTime(2026, 1, 1, 10, 0, 0), 19));

        // 現地時間 (不明なら日本時間)
        Assert.Equal(new DateTime(2026, 12, 24, 19, 0, 0),
            TimezoneMemoryStore.LocalNow(utcNow, null));
        Assert.Equal(new DateTime(2026, 12, 24, 10, 0, 0),
            TimezoneMemoryStore.LocalNow(utcNow, 0));
        Assert.Equal("UTC+9", TimezoneMemoryStore.FormatOffset(540));
        Assert.Equal("UTC-5", TimezoneMemoryStore.FormatOffset(-300));
        Assert.Equal("UTC+5:30", TimezoneMemoryStore.FormatOffset(330));
        Assert.Equal("UTC+0", TimezoneMemoryStore.FormatOffset(0));

        // 保存・削除・再起動後保持
        string dir = Path.Combine(Path.GetTempPath(), "timezone-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            var store = new TimezoneMemoryStore(dir);
            var uuid = new UUID("11111111-2222-3333-4444-555555555555");
            Assert.Null(store.Get(uuid));
            Assert.True(store.Set(uuid, "Test Resident", 0, "ロンドン"));
            Assert.False(store.Set(uuid, "Test Resident", 0, "ロンドン"));
            var entry = store.Get(uuid);
            Assert.NotNull(entry);
            Assert.Equal(0, entry!.OffsetMinutes);
            Assert.Equal("ロンドン", entry.Label);
            // 訂正できる
            Assert.True(store.Set(uuid, "Test Resident", 60, "UTC+1"));
            Assert.Equal(60, store.Get(uuid)!.OffsetMinutes);
            // 範囲外は保存しない
            Assert.False(store.Set(uuid, "Test Resident", 9999, "UTC+99"));
            // 再起動 (別インスタンス) 後も残る
            var reopened = new TimezoneMemoryStore(dir);
            Assert.Equal(60, reopened.Get(uuid)!.OffsetMinutes);
            // 忘れて、で消える
            Assert.True(store.Clear(uuid));
            Assert.False(store.Clear(uuid));
            Assert.Null(store.Get(uuid));

            // お祝い判定が相手の現地時間基準になること:
            // UTC 12/24 20:00 は日本時間12/25 05:00 だが、ロンドン (UTC+0) では12/24。
            var birthdays = new BirthdayMemoryStore(dir);
            Assert.True(birthdays.SetBirthday(uuid, "Test Resident", 12, 24, fromIm: false));
            var utcEvening = new DateTime(2026, 12, 24, 20, 0, 0);
            var londonNow = TimezoneMemoryStore.LocalNow(utcEvening, 0);
            var japanNow = TimezoneMemoryStore.LocalNow(utcEvening, null);
            Assert.Equal(25, japanNow.Day);
            Assert.True(birthdays.TryCelebrateBirthday(uuid, londonNow, isIm: false));
            Assert.False(birthdays.TryCelebrateBirthday(uuid, japanNow, isIm: false));
        } finally {
            Directory.Delete(dir, recursive: true);
        }
    }
}
