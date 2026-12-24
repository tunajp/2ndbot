using LibreMetaverse;
using SecondBot.Client;

internal static class TopicNudgeTests {
    static readonly UUID Alice = new UUID("11111111-1111-1111-1111-111111111111");
    static readonly UUID Bob = new UUID("22222222-2222-2222-2222-222222222222");
    static readonly DateTime T0 = new DateTime(2026, 12, 21, 12, 0, 0);

    public static void Run() {
        TestBasicNudgeOnce();
        TestTooFewTurns();
        TestSilenceWindow();
        TestSurroundingChatBlocks();
        TestNearbyAndBlocked();
        TestFarewell();
        TestEpisodeResetAndCooldown();
        TestTopicNotRepeated();
        TestEnglishPool();
    }

    static TopicNudge TwoTurns() {
        var nudge = new TopicNudge(new Random(42));
        nudge.RecordTurn(Alice, "Alice", "こんにちは", T0);
        nudge.RecordTurn(Alice, "Alice", "今日はいい天気だね", T0.AddMinutes(1));
        return nudge;
    }

    static void TestBasicNudgeOnce() {
        var nudge = TwoTurns();
        var result = nudge.TryNudge(T0.AddMinutes(7), T0.AddMinutes(1), true, false);
        if (result == null) throw new Exception("nudge did not fire after silence");
        if (result.Value.Partner != Alice || result.Value.Topic.Length == 0)
            throw new Exception("nudge partner/topic wrong");
        if (!result.Value.Diagnostic.Contains("turns=2"))
            throw new Exception("diagnostic missing turns: " + result.Value.Diagnostic);
        // 同じエピソードでは繰り返さない
        if (nudge.TryNudge(T0.AddMinutes(8), T0.AddMinutes(1), true, false) != null)
            throw new Exception("nudge repeated in same episode");
    }

    static void TestTooFewTurns() {
        var nudge = new TopicNudge(new Random(1));
        nudge.RecordTurn(Alice, "Alice", "こんにちは", T0);
        if (nudge.TryNudge(T0.AddMinutes(10), T0, true, false) != null)
            throw new Exception("nudge fired with only one turn");
    }

    static void TestSilenceWindow() {
        var nudge = TwoTurns();
        // 沈黙が短すぎる (最後の発言から3分)
        if (nudge.TryNudge(T0.AddMinutes(4), T0.AddMinutes(1), true, false) != null)
            throw new Exception("nudge fired too early");
        // 沈黙が長すぎる (最後の発言から20分)
        if (nudge.TryNudge(T0.AddMinutes(21), T0.AddMinutes(1), true, false) != null)
            throw new Exception("nudge fired after conversation long over");
    }

    static void TestSurroundingChatBlocks() {
        var nudge = TwoTurns();
        // 周りで別の会話が続いている (公開チャットが1分前)
        if (nudge.TryNudge(T0.AddMinutes(7), T0.AddMinutes(6), true, false) != null)
            throw new Exception("nudge interrupted surrounding chat");
    }

    static void TestNearbyAndBlocked() {
        var nudge = TwoTurns();
        if (nudge.TryNudge(T0.AddMinutes(7), T0.AddMinutes(1), false, false) != null)
            throw new Exception("nudge fired though partner left");
        if (nudge.TryNudge(T0.AddMinutes(7), T0.AddMinutes(1), true, true) != null)
            throw new Exception("nudge fired while blocked");
        // 条件が揃えばまだ振れる (ブロックで消費されない)
        if (nudge.TryNudge(T0.AddMinutes(8), T0.AddMinutes(1), true, false) == null)
            throw new Exception("nudge consumed by blocked attempt");
    }

    static void TestFarewell() {
        foreach (string text in new[] { "じゃあね、またね", "そろそろお風呂入ってくる", "bye!" }) {
            var nudge = new TopicNudge(new Random(2));
            nudge.RecordTurn(Alice, "Alice", "こんにちは", T0);
            nudge.RecordTurn(Alice, "Alice", text, T0.AddMinutes(1));
            if (nudge.TryNudge(T0.AddMinutes(7), T0.AddMinutes(1), true, false) != null)
                throw new Exception("nudge held back a leaving partner: " + text);
        }
        if (TopicNudge.IsFarewell("今日はいい天気だね"))
            throw new Exception("ordinary chat treated as farewell");
    }

    static void TestEpisodeResetAndCooldown() {
        var nudge = TwoTurns();
        if (nudge.TryNudge(T0.AddMinutes(7), T0.AddMinutes(1), true, false) == null)
            throw new Exception("first nudge did not fire");
        // 別の相手と新しい会話が始まっても、30分のクールダウン中は振らない
        nudge.RecordTurn(Bob, "Bob", "やあ", T0.AddMinutes(10));
        nudge.RecordTurn(Bob, "Bob", "元気？", T0.AddMinutes(11));
        if (nudge.Partner != Bob || nudge.Turns != 2)
            throw new Exception("episode did not reset for new partner");
        if (nudge.TryNudge(T0.AddMinutes(17), T0.AddMinutes(11), true, false) != null)
            throw new Exception("nudge fired inside cooldown");
        // クールダウン明け (前回から30分超) かつ沈黙が窓内なら振れる。
        // Bobとの会話を続けてから沈黙させる。
        nudge.RecordTurn(Bob, "Bob", "そうだね", T0.AddMinutes(35));
        nudge.RecordTurn(Bob, "Bob", "うん", T0.AddMinutes(36));
        if (nudge.TryNudge(T0.AddMinutes(42), T0.AddMinutes(36), true, false) == null)
            throw new Exception("nudge did not fire after cooldown");
    }

    static void TestTopicNotRepeated() {
        var nudge = new TopicNudge(new Random(7));
        string? first = null;
        DateTime t = T0;
        for (int i = 0; i < 2; i++) {
            nudge.RecordTurn(Alice, "Alice", "こんにちは", t);
            nudge.RecordTurn(Alice, "Alice", "元気？", t.AddMinutes(1));
            var result = nudge.TryNudge(t.AddMinutes(7), t.AddMinutes(1), true, false);
            if (result == null) throw new Exception("nudge did not fire in repeat test");
            if (first != null && result.Value.Topic == first)
                throw new Exception("same topic repeated back to back");
            first = result.Value.Topic;
            t = t.AddMinutes(60);
        }
    }

    static void TestEnglishPool() {
        // 英語で話した相手には英語の話題プールから振る
        var lang = Lang.Load("ja", null);
        var nudge = new TopicNudge(new Random(3), lang);
        nudge.RecordTurn(Alice, "Alice", "hello there", T0);
        nudge.RecordTurn(Alice, "Alice", "nice weather today", T0.AddMinutes(1));
        var result = nudge.TryNudge(T0.AddMinutes(7), T0.AddMinutes(1), true, false);
        if (result == null) throw new Exception("english nudge did not fire");
        if (!lang.PatternsFor("en", "topic.topics").Contains(result.Value.Topic))
            throw new Exception("english partner got a non-english topic: " + result.Value.Topic);
        if (!result.Value.Diagnostic.Contains("language=en"))
            throw new Exception("diagnostic missing language: " + result.Value.Diagnostic);
        // 日本語プールと英語プールは混ざらない
        if (lang.PatternsFor("ja", "topic.topics")
                .Intersect(lang.PatternsFor("en", "topic.topics")).Any())
            throw new Exception("topic pools overlap between languages");
    }
}
