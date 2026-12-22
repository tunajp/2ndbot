using SecondBot.Client;

internal static class RepeatQuestionTests {
    public static void Run() {
        TestExactRepeat();
        TestPunctuationAndFiller();
        TestSimilarWording();
        TestShortGreetingIgnored();
        TestNegationIsDifferent();
        TestDifferentQuestion();
        TestLookbackLimit();
        TestMostRecentMatch();
        TestInstructionHasNoUserText();
    }

    static void TestExactRepeat() {
        var match = RepeatQuestion.Find(
            new[] { "今日の天気はどうかな", "好きな食べ物は何ですか" },
            "好きな食べ物は何ですか");
        if (match == null || match.Value.TurnsAgo != 1 || match.Value.Similarity < 0.99)
            throw new Exception("exact repeat not detected");
    }

    static void TestPunctuationAndFiller() {
        var match = RepeatQuestion.Find(
            new[] { "好きな食べ物は何ですか？" },
            "好きな食べ物は 何ですか〜！");
        if (match == null) throw new Exception("punctuation variant not detected");
    }

    static void TestSimilarWording() {
        var match = RepeatQuestion.Find(
            new[] { "この場所にはいつから住んでいるのですか" },
            "この場所にはいつから住んでいるんですか");
        if (match == null) throw new Exception("similar wording not detected");
    }

    static void TestShortGreetingIgnored() {
        if (RepeatQuestion.Find(new[] { "こんにちは" }, "こんにちは") != null)
            throw new Exception("short greeting treated as repeat question");
        if (RepeatQuestion.Find(new[] { "ありがとう" }, "ありがとう！") != null)
            throw new Exception("short thanks treated as repeat question");
    }

    static void TestNegationIsDifferent() {
        if (RepeatQuestion.Find(
                new[] { "明日は一緒に散歩に行きたいな" },
                "明日は一緒に散歩に行きたくないな") != null)
            throw new Exception("negated sentence treated as same question");
    }

    static void TestDifferentQuestion() {
        if (RepeatQuestion.Find(
                new[] { "好きな食べ物は何ですか" },
                "好きな音楽は何ですか") != null)
            throw new Exception("different question treated as repeat");
        if (RepeatQuestion.Find(
                new[] { "今日の天気はどうかな" },
                "明日の予定を教えてほしいな") != null)
            throw new Exception("unrelated question treated as repeat");
    }

    static void TestLookbackLimit() {
        var history = new List<string> { "好きな食べ物は何ですか" };
        for (int i = 0; i < RepeatQuestion.LookbackTurns; i++) {
            history.Add("別の話題その" + i + "について話そうよ");
        }
        if (RepeatQuestion.Find(history, "好きな食べ物は何ですか") != null)
            throw new Exception("repeat beyond lookback detected");
    }

    static void TestMostRecentMatch() {
        var match = RepeatQuestion.Find(
            new[] { "好きな食べ物は何ですか", "今日の天気はどうかな", "好きな食べ物は何ですか？" },
            "好きな食べ物は何ですか");
        if (match == null || match.Value.TurnsAgo != 1)
            throw new Exception("most recent match not chosen");
    }

    static void TestInstructionHasNoUserText() {
        string instruction = RepeatQuestion.Instruction();
        if (!instruction.Contains("言い回し") || !instruction.Contains("変えずに"))
            throw new Exception("instruction missing rephrase guidance");
    }
}
