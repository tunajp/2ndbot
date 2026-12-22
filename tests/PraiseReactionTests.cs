using SecondBot.Client;

internal static class PraiseReactionTests {
    public static void Run() {
        TestFindsPraise();
        TestStretchedWords();
        TestNegationIgnored();
        TestNoPraise();
        TestAddressedAndBlocked();
        TestCooldown();
    }

    static void TestFindsPraise() {
        if (PraiseReaction.FindPraise("立川君、すごいね！") != "すごい")
            throw new Exception("praise not found");
        if (PraiseReaction.FindPraise("えらいえらい") != "えらい")
            throw new Exception("erai not found");
        if (PraiseReaction.FindPraise("good job!") != "good job")
            throw new Exception("english praise not found");
    }

    static void TestStretchedWords() {
        if (PraiseReaction.FindPraise("すごーい！") == null)
            throw new Exception("stretched sugoi not found");
        if (PraiseReaction.FindPraise("すっごいね") == null)
            throw new Exception("suggoi not found");
        if (PraiseReaction.FindPraise("かわいー") == null)
            throw new Exception("stretched kawaii not found");
    }

    static void TestNegationIgnored() {
        if (PraiseReaction.FindPraise("すごくないよ") != null)
            throw new Exception("negated praise counted");
        if (PraiseReaction.FindPraise("かわいくない") != null)
            throw new Exception("negated kawaii counted");
        if (PraiseReaction.FindPraise("すごくないけどかわいい") != "かわいい")
            throw new Exception("praise after negation not found");
    }

    static void TestNoPraise() {
        if (PraiseReaction.FindPraise("今日はいい天気だね") != null)
            throw new Exception("plain chat counted as praise");
        if (PraiseReaction.FindPraise("") != null)
            throw new Exception("empty counted as praise");
        if (PraiseReaction.FindPraise(null) != null)
            throw new Exception("null counted as praise");
    }

    static void TestAddressedAndBlocked() {
        var reaction = new PraiseReaction();
        var now = new DateTime(2026, 12, 22, 17, 0, 0);
        if (reaction.TryReact("すごいね", addressed: false, blocked: false, now) != null)
            throw new Exception("reacted to praise not addressed to bot");
        if (reaction.TryReact("すごいね", addressed: true, blocked: true, now) != null)
            throw new Exception("reacted while blocked");
        // 上の2回でクールダウンが始まっていないこと
        if (reaction.TryReact("すごいね", addressed: true, blocked: false, now) == null)
            throw new Exception("did not react to addressed praise");
    }

    static void TestCooldown() {
        var reaction = new PraiseReaction();
        var now = new DateTime(2026, 12, 22, 17, 0, 0);
        if (reaction.TryReact("かわいい", true, false, now) == null)
            throw new Exception("first praise did not react");
        if (reaction.TryReact("かわいい", true, false, now.AddSeconds(30)) != null)
            throw new Exception("reacted during cooldown");
        if (reaction.TryReact("かわいい", true, false, now.AddSeconds(61)) == null)
            throw new Exception("did not react after cooldown");
    }
}
