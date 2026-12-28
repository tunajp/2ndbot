using SecondBot.Client;

internal static class ChatMessageSplitterTests {
    public static void Run() {
        TestShortMessageUnchanged();
        TestSplitsAtSentenceEnd();
        TestKeepsUrlIntact();
        TestHardCutWithoutBreak();
        TestSurrogatePairNotBroken();
        TestAllChunksWithinLimit();
    }

    static void TestShortMessageUnchanged() {
        var chunks = ChatMessageSplitter.Split("こんにちは！");
        if (chunks.Count != 1 || chunks[0] != "こんにちは！")
            throw new Exception("short message changed");
        if (ChatMessageSplitter.Split("").Count != 1)
            throw new Exception("empty message should stay one chunk");
        if (ChatMessageSplitter.Split(null).Count != 1)
            throw new Exception("null message should stay one chunk");
        string exact = new string('あ', ChatMessageSplitter.MaxChunkLength);
        if (ChatMessageSplitter.Split(exact).Count != 1)
            throw new Exception("message at limit should not split");
    }

    static void TestSplitsAtSentenceEnd() {
        string first = new string('あ', 600) + "。";
        string second = new string('い', 600) + "！";
        var chunks = ChatMessageSplitter.Split(first + second);
        if (chunks.Count != 2)
            throw new Exception("expected 2 chunks, got " + chunks.Count);
        if (chunks[0] != first)
            throw new Exception("first chunk should end at sentence end");
        if (chunks[1] != second)
            throw new Exception("second chunk mismatch");
    }

    static void TestKeepsUrlIntact() {
        string url = "https://example.com/" + new string('a', 180);
        string message = new string('あ', 800) + " " + url;
        var chunks = ChatMessageSplitter.Split(message);
        if (chunks.Count != 2)
            throw new Exception("expected 2 chunks for url message");
        if (chunks[1] != url)
            throw new Exception("url was split or altered");
    }

    static void TestHardCutWithoutBreak() {
        string message = new string('あ', 2000);
        var chunks = ChatMessageSplitter.Split(message);
        if (chunks.Count != 3)
            throw new Exception("expected 3 chunks, got " + chunks.Count);
        if (string.Concat(chunks) != message)
            throw new Exception("hard cut lost characters");
    }

    static void TestSurrogatePairNotBroken() {
        // 上限の直前に絵文字 (サロゲートペア) が来ても壊れないこと
        string message = new string('あ', 899) + "😀" + new string('い', 100);
        var chunks = ChatMessageSplitter.Split(message);
        foreach (string chunk in chunks) {
            if (chunk.Length > 0 && char.IsHighSurrogate(chunk[chunk.Length - 1]))
                throw new Exception("chunk ends with lone high surrogate");
            if (chunk.Length > 0 && char.IsLowSurrogate(chunk[0]))
                throw new Exception("chunk starts with lone low surrogate");
        }
        if (string.Concat(chunks) != message)
            throw new Exception("surrogate split lost characters");
    }

    static void TestAllChunksWithinLimit() {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < 50; i++)
            sb.Append("これはテストの文です。少し長めに書いてみますね！");
        var chunks = ChatMessageSplitter.Split(sb.ToString());
        if (chunks.Count < 2)
            throw new Exception("long message should split");
        foreach (string chunk in chunks) {
            if (chunk.Length > ChatMessageSplitter.MaxChunkLength)
                throw new Exception("chunk over limit: " + chunk.Length);
            if (chunk.Length == 0)
                throw new Exception("empty chunk produced");
        }
    }
}
