using SecondBot.Client;

internal static class SleepyLateNightTests {
    public static void Run() {
        TestLateNightRange();
        TestCooldown();
        TestDaytimeDoesNotConsumeCooldown();
        TestInstructionKeepsConversation();
    }

    // 日本時間の DateTime を UTC に直す (判定は UTC 入力)。
    static DateTime UtcFromJst(int hour, int minute = 0) {
        return new DateTime(2026, 12, 23, hour, minute, 0, DateTimeKind.Utc).AddHours(-9);
    }

    static void TestLateNightRange() {
        if (SleepyLateNight.IsLateNightJst(new DateTime(2026, 12, 23, 22, 59, 0)))
            throw new Exception("22:59 should not be late night");
        if (!SleepyLateNight.IsLateNightJst(new DateTime(2026, 12, 23, 23, 0, 0)))
            throw new Exception("23:00 should be late night");
        if (!SleepyLateNight.IsLateNightJst(new DateTime(2026, 12, 24, 0, 30, 0)))
            throw new Exception("00:30 should be late night");
        if (!SleepyLateNight.IsLateNightJst(new DateTime(2026, 12, 24, 4, 59, 0)))
            throw new Exception("04:59 should be late night");
        if (SleepyLateNight.IsLateNightJst(new DateTime(2026, 12, 24, 5, 0, 0)))
            throw new Exception("05:00 should not be late night");
        if (SleepyLateNight.IsLateNightJst(new DateTime(2026, 12, 23, 12, 0, 0)))
            throw new Exception("noon should not be late night");
    }

    static void TestCooldown() {
        var sleepy = new SleepyLateNight();
        if (sleepy.TryInstruction(UtcFromJst(23, 10)) != "23:10")
            throw new Exception("first late-night reply should get the instruction");
        if (sleepy.TryInstruction(UtcFromJst(23, 30)) != null)
            throw new Exception("within cooldown should not repeat");
        if (sleepy.TryInstruction(UtcFromJst(1, 9).AddDays(1)) != null)
            throw new Exception("just under 2 hours should not repeat");
        if (sleepy.TryInstruction(UtcFromJst(1, 10).AddDays(1)) != "01:10")
            throw new Exception("after 2 hours should get the instruction again");
    }

    static void TestDaytimeDoesNotConsumeCooldown() {
        var sleepy = new SleepyLateNight();
        if (sleepy.TryInstruction(UtcFromJst(15, 0)) != null)
            throw new Exception("daytime should not get the instruction");
        if (sleepy.TryInstruction(UtcFromJst(23, 0)) != "23:00")
            throw new Exception("daytime check must not consume the cooldown");
    }

    static void TestInstructionKeepsConversation() {
        string instruction = SleepyLateNight.Instruction();
        if (!instruction.Contains("切り上げたり"))
            throw new Exception("instruction should forbid ending the conversation");
        if (!instruction.Contains("省略したりしない"))
            throw new Exception("instruction should forbid omitting important content");
    }
}
