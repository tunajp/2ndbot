using SecondBot.Client;

internal static class SeasonalGreetingTests {
    public static void Run() {
        TestEventDates();
        TestOncePerPersonPerEvent();
        TestJstConversion();
        TestInstructionDoesNotForce();
    }

    // 日本時間の DateTime を UTC に直す (判定は UTC 入力)。
    static DateTime UtcFromJst(int year, int month, int day, int hour = 12, int minute = 0) {
        return new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Utc).AddHours(-9);
    }

    static void TestEventDates() {
        if (SeasonalGreeting.EventOnJst(new DateTime(2026, 12, 24))?.Key != "christmas-eve")
            throw new Exception("Dec 24 should be christmas-eve");
        if (SeasonalGreeting.EventOnJst(new DateTime(2026, 12, 25))?.Key != "christmas")
            throw new Exception("Dec 25 should be christmas");
        if (SeasonalGreeting.EventOnJst(new DateTime(2026, 12, 23)) != null)
            throw new Exception("Dec 23 should not be an event day");
        if (SeasonalGreeting.EventOnJst(new DateTime(2027, 1, 1))?.Key != "new-year")
            throw new Exception("Jan 1 should be new-year");
        if (SeasonalGreeting.EventOnJst(new DateTime(2027, 1, 3))?.Key != "new-year")
            throw new Exception("Jan 3 should still be new-year");
        if (SeasonalGreeting.EventOnJst(new DateTime(2027, 1, 4)) != null)
            throw new Exception("Jan 4 should not be an event day");
        if (SeasonalGreeting.EventOnJst(new DateTime(2026, 12, 31))?.Key != "new-years-eve")
            throw new Exception("Dec 31 should be new-years-eve");
        if (SeasonalGreeting.EventOnJst(new DateTime(2027, 7, 7))?.Key != "tanabata")
            throw new Exception("Jul 7 should be tanabata");
    }

    static void TestOncePerPersonPerEvent() {
        var greeting = new SeasonalGreeting();
        if (greeting.TryInstruction(UtcFromJst(2026, 12, 25), "person-a")?.Key != "christmas")
            throw new Exception("first christmas reply to a person should get the instruction");
        if (greeting.TryInstruction(UtcFromJst(2026, 12, 25, 18), "person-a") != null)
            throw new Exception("same person should not be greeted twice for one event");
        if (greeting.TryInstruction(UtcFromJst(2026, 12, 25, 18), "person-b")?.Key != "christmas")
            throw new Exception("a different person should still get the greeting");
        if (greeting.TryInstruction(UtcFromJst(2026, 12, 26), "person-a") != null)
            throw new Exception("non-event day should not get the instruction");
        // 正月三が日はまとめて1回だけ (元日に言ったら2日には繰り返さない)。
        if (greeting.TryInstruction(UtcFromJst(2027, 1, 1), "person-a")?.Key != "new-year")
            throw new Exception("new year should greet again after the year changes");
        if (greeting.TryInstruction(UtcFromJst(2027, 1, 2), "person-a") != null)
            throw new Exception("new-year greeting should be once across Jan 1-3");
        // 翌年の同じ行事ではまた挨拶できる。
        if (greeting.TryInstruction(UtcFromJst(2027, 12, 25), "person-a")?.Key != "christmas")
            throw new Exception("next year's christmas should greet again");
    }

    static void TestJstConversion() {
        var greeting = new SeasonalGreeting();
        // UTC 12/24 14:59 は日本時間 12/24 23:59 (イブ)、15:00 で 12/25 00:00 (クリスマス)。
        var eveUtc = new DateTime(2026, 12, 24, 14, 59, 0, DateTimeKind.Utc);
        if (greeting.TryInstruction(eveUtc, "person-a")?.Key != "christmas-eve")
            throw new Exception("UTC Dec 24 14:59 should be christmas-eve in JST");
        if (greeting.TryInstruction(eveUtc.AddMinutes(1), "person-a")?.Key != "christmas")
            throw new Exception("UTC Dec 24 15:00 should be christmas in JST");
    }

    static void TestInstructionDoesNotForce() {
        var seasonalEvent = SeasonalGreeting.EventOnJst(new DateTime(2026, 12, 25))!;
        string instruction = SeasonalGreeting.Instruction(seasonalEvent);
        if (!instruction.Contains("メリークリスマス"))
            throw new Exception("instruction should carry the greeting");
        if (!instruction.Contains("相手の言語"))
            throw new Exception("instruction should greet in the other person's language");
        if (!instruction.Contains("無理に入れず"))
            throw new Exception("instruction should not force the greeting");
        if (!instruction.Contains("省略しない"))
            throw new Exception("instruction should forbid omitting the answer");
    }
}
