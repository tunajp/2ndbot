using LibreMetaverse;
using SecondBot.Client;

// 誕生日・レズデイ (issue #145) のテスト。
public static class BirthdayMemoryTests {
    public static void Run() {
        var jst = new DateTime(2026, 12, 24, 18, 0, 0);

        // 自然な申告を拾う
        Assert.Equal((12, 24), BirthdayParser.Parse("私の誕生日は12月24日だよ", jst));
        Assert.Equal((1, 5), BirthdayParser.Parse("誕生日、1月5日なんだ", jst));
        Assert.Equal((3, 3), BirthdayParser.Parse("3月3日が誕生日です", jst));
        Assert.Equal((12, 24), BirthdayParser.Parse("今日誕生日なんだ！", jst));
        Assert.Equal((12, 25), BirthdayParser.Parse("明日誕生日だよ", jst));
        Assert.Equal((12, 24), BirthdayParser.Parse("my birthday is December 24", jst));
        Assert.Equal((12, 24), BirthdayParser.Parse("My birthday is 12/24", jst));
        Assert.Equal((2, 29), BirthdayParser.Parse("私の誕生日は2月29日", jst));

        // 他人の話・質問・不正な日付は拾わない
        Assert.Null(BirthdayParser.Parse("あかねの誕生日は12月24日だよ", jst));
        Assert.Null(BirthdayParser.Parse("彼女の誕生日は明日だよ", jst));
        Assert.Null(BirthdayParser.Parse("誕生日はいつ？", jst));
        Assert.Null(BirthdayParser.Parse("私の誕生日は13月40日", jst));
        Assert.Null(BirthdayParser.Parse("私の誕生日は2月30日", jst));
        Assert.Null(BirthdayParser.Parse("今日はいい天気だね", jst));

        Assert.True(BirthdayParser.IsForgetRequest("誕生日を忘れて"));
        Assert.True(BirthdayParser.IsForgetRequest("please forget my birthday"));
        Assert.False(BirthdayParser.IsForgetRequest("私の誕生日は12月24日"));

        // Born 文字列から月日だけ
        Assert.Equal((6, 15), BirthdayParser.ParseBornOn("2007-06-15"));
        Assert.Equal((6, 15), BirthdayParser.ParseBornOn("6/15/2007"));
        Assert.Null(BirthdayParser.ParseBornOn(""));
        Assert.Null(BirthdayParser.ParseBornOn("unknown"));
        Assert.Null(BirthdayParser.ParseBornOn("2007-13-40"));

        // 保存・お祝い判定 (IMで覚えた誕生日は公開で明かさない、年1回)
        string dir = Path.Combine(Path.GetTempPath(), "birthday-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            var store = new BirthdayMemoryStore(dir);
            var uuid = new UUID("11111111-2222-3333-4444-555555555555");
            Assert.True(store.SetBirthday(uuid, "Test Resident", 12, 24, fromIm: true));
            Assert.False(store.SetBirthday(uuid, "Test Resident", 12, 24, fromIm: true));
            // 公開チャットではお祝いしない (記録も消費しない)
            Assert.False(store.TryCelebrateBirthday(uuid, jst, isIm: false));
            Assert.True(store.TryCelebrateBirthday(uuid, jst, isIm: true));
            // 同じ年は二度お祝いしない。翌年はお祝いする
            Assert.False(store.TryCelebrateBirthday(uuid, jst, isIm: true));
            Assert.True(store.TryCelebrateBirthday(uuid, jst.AddYears(1), isIm: true));
            // 別の日はお祝いしない
            Assert.False(store.TryCelebrateBirthday(uuid, new DateTime(2028, 12, 25), isIm: true));

            // 再起動 (別インスタンス) 後もお祝い済み年が残る
            var reopened = new BirthdayMemoryStore(dir);
            Assert.False(reopened.TryCelebrateBirthday(uuid, jst.AddYears(1), isIm: true));

            // レズデイは公開でもお祝い可、年1回
            Assert.True(store.SetRezDay(uuid, "Test Resident", 6, 15));
            Assert.True(store.TryCelebrateRezDay(uuid, new DateTime(2027, 6, 15)));
            Assert.False(store.TryCelebrateRezDay(uuid, new DateTime(2027, 6, 15)));
            Assert.True(store.TryCelebrateRezDay(uuid, new DateTime(2028, 6, 15)));

            // 忘れて、で誕生日だけ消える (レズデイは残る)
            Assert.True(store.ClearBirthday(uuid));
            Assert.False(store.ClearBirthday(uuid));
            var entry = store.Get(uuid);
            Assert.NotNull(entry);
            Assert.Equal(0, entry!.Month);
            Assert.Equal(6, entry.RezMonth);
        } finally {
            Directory.Delete(dir, recursive: true);
        }

        // 自分からIMでお祝いする判定 (現地20時以降、フレンドはオンラインのみ)
        var entry2 = new BirthdayEntry { Month = 12, Day = 24, RezMonth = 6, RezDay = 15 };
        var evening = new DateTime(2026, 12, 24, 20, 30, 0);
        // 20時前は送らない
        Assert.Equal(ProactiveCelebration.Decision.None,
            ProactiveCelebration.Decide(entry2, evening.AddHours(-1), false, false, true));
        // フレンドじゃない人はオンライン不明でも送っておく
        Assert.Equal(ProactiveCelebration.Decision.SendBirthday,
            ProactiveCelebration.Decide(entry2, evening, false, false, true));
        // SLフレンドはオンラインのときだけ。オフラインなら諦める
        Assert.Equal(ProactiveCelebration.Decision.SendBirthday,
            ProactiveCelebration.Decide(entry2, evening, true, true, true));
        Assert.Equal(ProactiveCelebration.Decision.FriendOffline,
            ProactiveCelebration.Decide(entry2, evening, true, false, true));
        // 会話で既にお祝い済みなら送らない
        entry2.LastCelebratedYear = 2026;
        Assert.Equal(ProactiveCelebration.Decision.None,
            ProactiveCelebration.Decide(entry2, evening, false, false, true));
        entry2.LastCelebratedYear = 0;
        // 別の日は送らない
        Assert.Equal(ProactiveCelebration.Decision.None,
            ProactiveCelebration.Decide(entry2, evening.AddDays(1), false, false, true));
        // レズデイは話したことがある人だけ
        var rezEvening = new DateTime(2026, 6, 15, 21, 0, 0);
        Assert.Equal(ProactiveCelebration.Decision.SendRezDay,
            ProactiveCelebration.Decide(entry2, rezEvening, false, false, true));
        Assert.Equal(ProactiveCelebration.Decision.None,
            ProactiveCelebration.Decide(entry2, rezEvening, false, false, false));
        // 誕生日とレズデイが同じ日なら誕生日を優先
        var both = new BirthdayEntry { Month = 6, Day = 15, RezMonth = 6, RezDay = 15 };
        Assert.Equal(ProactiveCelebration.Decision.SendBirthday,
            ProactiveCelebration.Decide(both, rezEvening, false, false, true));
    }
}
