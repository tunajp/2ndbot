using SecondBot.Client;

internal static class PraiseReactionTests {
    public static void Run() {
        TestFindsPraise();
        TestStretchedWords();
        TestNegationIgnored();
        TestNoPraise();
        TestAddressedAndBlocked();
        TestCooldown();
        TestPraiseGestureParsing();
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

    // PraiseGesture: 有効なUUIDだけ採用し、未設定・ゼロ・不正値は
    // フォールバック (null) に倒れること。
    static void TestPraiseGestureParsing() {
        static LibreMetaverse.UUID? Parse(string json) {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return Gestures.ParsePraiseGesture(doc.RootElement);
        }
        var valid = Parse(
            "{\"PraiseGesture\":\"11111111-2222-3333-4444-555555555555\"}");
        if (valid == null || valid.Value == LibreMetaverse.UUID.Zero)
            throw new Exception("valid praise gesture not parsed");
        if (Parse("{}") != null)
            throw new Exception("missing praise gesture should fall back");
        if (Parse("{\"PraiseGesture\":\"00000000-0000-0000-0000-000000000000\"}") != null)
            throw new Exception("zero praise gesture should fall back");
        if (Parse("{\"PraiseGesture\":\"not-a-uuid\"}") != null)
            throw new Exception("invalid praise gesture should fall back");
        if (Parse("{\"PraiseGesture\":123}") != null)
            throw new Exception("non-string praise gesture should fall back");
        if (Parse("{\"PraiseGesture\":\"\"}") != null)
            throw new Exception("empty praise gesture should fall back");
    }
}
