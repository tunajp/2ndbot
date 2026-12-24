using LibreMetaverse;
using SecondBot.Client;

// 伝言板・共有メモ・ブラックリストの言語ファイル化 (board パターン) と
// プロンプト指示の言語条件付けのテスト。
internal static class SharedCommandParserTests {
    public static void Run() {
        var lang = Lang.Load("ja", null);
        TestEnglishBoard(lang);
        TestJapaneseBoard(lang);
        TestStrictness(lang);
        TestInvalidPatterns();
        TestAmbiguousRecipient();
        TestReplyStrings(lang);
        TestPromptConditions();
    }

    private static void Expect(Lang lang, string text,
            SharedCommandParser.Kind kind, string name, string body, string language) {
        var result = SharedCommandParser.Parse(text, lang);
        if (result.Kind != kind || result.Name != name
                || result.Body != body || result.Language != language) {
            throw new Exception("board parse failed for [" + text + "]: "
                + result.Kind + " name=[" + result.Name + "] body=["
                + result.Body + "] lang=" + result.Language);
        }
    }

    private static void TestEnglishBoard(Lang lang) {
        Expect(lang, "tell Alice Smith: hello there",
            SharedCommandParser.Kind.Message, "Alice Smith", "hello there", "en");
        Expect(lang, "leave a message for Bob: see you at 9",
            SharedCommandParser.Kind.Message, "Bob", "see you at 9", "en");
        Expect(lang, "message for Bob: hi",
            SharedCommandParser.Kind.Message, "Bob", "hi", "en");
        Expect(lang, "tell everyone: party on Friday",
            SharedCommandParser.Kind.NoteAdd, "", "party on Friday", "en");
        Expect(lang, "shared note: I moved sims",
            SharedCommandParser.Kind.NoteAdd, "", "I moved sims", "en");
        Expect(lang, "blacklist Alice Smith",
            SharedCommandParser.Kind.BlacklistAdd, "Alice Smith", "", "en");
        Expect(lang, "add Alice to my blacklist",
            SharedCommandParser.Kind.BlacklistAdd, "Alice", "", "en");
        Expect(lang, "unblacklist Alice",
            SharedCommandParser.Kind.BlacklistRemove, "Alice", "", "en");
        Expect(lang, "remove Alice from my blacklist",
            SharedCommandParser.Kind.BlacklistRemove, "Alice", "", "en");
        Expect(lang, "show my blacklist",
            SharedCommandParser.Kind.BlacklistShow, "", "", "en");
        Expect(lang, "delete my shared notes",
            SharedCommandParser.Kind.NoteDelete, "", "", "en");
        Expect(lang, "say hi to Alice",
            SharedCommandParser.Kind.NaturalMessage, "Alice", "hi", "en");
        Expect(lang, "give Alice my regards",
            SharedCommandParser.Kind.NaturalMessage, "Alice", "my regards", "en");
    }

    private static void TestJapaneseBoard(Lang lang) {
        Expect(lang, "bobに伝えて：やあ",
            SharedCommandParser.Kind.Message, "bob", "やあ", "ja");
        Expect(lang, "bobへ伝言：明日行くね",
            SharedCommandParser.Kind.Message, "bob", "明日行くね", "ja");
        Expect(lang, "bobによろしく言っといて",
            SharedCommandParser.Kind.NaturalMessage, "bob", "よろしく", "ja");
        Expect(lang, "bobによろしく",
            SharedCommandParser.Kind.NaturalMessage, "bob", "よろしく", "ja");
        Expect(lang, "みんなに教えておいて：近況だよ",
            SharedCommandParser.Kind.NoteAdd, "", "近況だよ", "ja");
        Expect(lang, "共有メモを消して",
            SharedCommandParser.Kind.NoteDelete, "", "", "ja");
        Expect(lang, "aliceをブラックリストに入れて",
            SharedCommandParser.Kind.BlacklistAdd, "alice", "", "ja");
        Expect(lang, "aliceをブラックリストから外して",
            SharedCommandParser.Kind.BlacklistRemove, "alice", "", "ja");
        Expect(lang, "ブラックリスト見せて",
            SharedCommandParser.Kind.BlacklistShow, "", "", "ja");
    }

    private static void TestStrictness(Lang lang) {
        // 区切り (コロン) が無い・行頭でないものは伝言にしない
        foreach (string text in new[] {
                "please tell Alice hello",
                "I said tell Alice: hi",
                "tell Alice:",
                "tell : hi",
                "blacklist",
                "shared note without colon",
                "hello there",
                "",
            }) {
            var result = SharedCommandParser.Parse(text, lang);
            if (result.Kind != SharedCommandParser.Kind.None)
                throw new Exception("ordinary chat matched board command: [" + text
                    + "] -> " + result.Kind);
        }
    }

    private static void TestInvalidPatterns() {
        // 必須グループが無い・アンカーが無いパターンは無効化される
        var broken = Lang.FromJson("en",
            """{"board":{"message":["^(?<name>.+?)に伝えて$"]}}""",
            """{"board":{"message":["tell (?<name>.+?): (?<body>.+)"]}}""");
        if (SharedCommandParser.Parse("bobに伝えて", broken).Kind
                != SharedCommandParser.Kind.None)
            throw new Exception("pattern without body group was used");
        if (SharedCommandParser.Parse("tell Alice: hi", broken).Kind
                != SharedCommandParser.Kind.None)
            throw new Exception("pattern without ^ anchor was used");
        // 壊れた正規表現は不一致扱いで落ちない
        var invalid = Lang.FromJson("en",
            """{"board":{"message":["^(?<name>(?<body>"]}}""", "{}");
        if (SharedCommandParser.Parse("tell Alice: hi", invalid).Kind
                != SharedCommandParser.Kind.None)
            throw new Exception("broken regex matched");
    }

    private static void TestAmbiguousRecipient() {
        // 同名の仲いい人が複数いたら宛先解決は曖昧として拒否される
        string root = Path.Combine(Path.GetTempPath(),
            "2ndbot-board-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            var alice1 = new UUID("11111111-1111-1111-1111-111111111111");
            var alice2 = new UUID("22222222-2222-2222-2222-222222222222");
            File.WriteAllText(Path.Combine(root, "friends.json"),
                "[{\"Name\":\"alice\",\"Uuid\":\"" + alice1 + "\"},"
                + "{\"Name\":\"alice\",\"Uuid\":\"" + alice2 + "\"}]");
            var store = new SharedMemoryStore(root);
            if (store.ResolveFriend("alice") != null)
                throw new Exception("ambiguous recipient was resolved");
            if (store.AddMessage(alice1, "alice", store.ResolveFriend("alice")!, "hi")
                    == BoardResult.Ok)
                throw new Exception("message to ambiguous recipient was accepted");
        } finally {
            Directory.Delete(root, true);
        }
    }

    private static void TestReplyStrings(Lang lang) {
        // 返答文が日英そろっている (キー自体が返ってこない)
        foreach (string key in new[] {
                "reply.board_cannot", "reply.board_blacklist_empty",
                "reply.board_blacklist_list", "reply.board_blacklist_added",
                "reply.board_blacklist_removed", "reply.board_notes_deleted",
                "reply.board_notes_none", "reply.board_note_saved",
                "reply.board_note_too_long", "reply.board_note_full",
                "reply.board_message_saved", "reply.board_message_too_long",
                "reply.board_message_full", "reply.board_message_cannot",
                "reply.board_message_no_recipient", "reply.board_delivered",
                "reply.board_delivery_notice", "reply.empty_fallback",
            }) {
            if (lang.GetFor("ja", key) == key || lang.GetFor("en", key) == key)
                throw new Exception("missing reply string: " + key);
        }
        Assert.Contains("Message from Alice",
            lang.FormatFor("en", "reply.board_delivered", "Alice", "2026/12/24 20:00", "hi"));
        Assert.Contains("Aliceからの伝言",
            lang.FormatFor("ja", "reply.board_delivered", "Alice", "2026/12/24 20:00", "hi"));
        Assert.Equal("yeah!", lang.GetFor("en", "reply.empty_fallback"));
        Assert.Equal("うん！", lang.GetFor("ja", "reply.empty_fallback"));
        // パターンは全言語和集合で、当たった言語が分かる
        var patterns = lang.PatternsWithLanguage("board.message");
        Assert.Contains(("ja", patterns.First(p => p.Language == "ja").Pattern), patterns);
        Assert.Contains(("en", patterns.First(p => p.Language == "en").Pattern), patterns);
    }

    private static void TestPromptConditions() {
        // 「さん」付けは日本語のときだけ。申告と仲いい人は優先。
        Assert.Equal("Aliceさん", IdleTalkCommand.CallNameFor("Alice", false, "ja", null));
        Assert.Equal("Alice", IdleTalkCommand.CallNameFor("Alice", false, "en", null));
        Assert.Equal("Alice", IdleTalkCommand.CallNameFor("Alice", true, "ja", null));
        Assert.Equal("ありす", IdleTalkCommand.CallNameFor("Alice", false, "en", "ありす"));

        // 時間指示: 挨拶例は相手言語、時刻はタイムゾーン明示
        var utc = new DateTime(2026, 12, 24, 0, 0, 0, DateTimeKind.Utc);
        string jaUnknown = IdleTalkCommand.TimeInstructionText(utc, null, "", "ja");
        Assert.Contains("日本時間であることを明示", jaUnknown);
        Assert.Contains("おはよう", jaUnknown);
        string enUnknown = IdleTalkCommand.TimeInstructionText(utc, null, "", "en");
        Assert.Contains("日本時間であることを明示", enUnknown);
        Assert.Contains("good morning", enUnknown);
        Assert.DoesNotContain("おはよう", enUnknown);
        string enLondon = IdleTalkCommand.TimeInstructionText(utc, 0, "London", "en");
        Assert.Contains("相手の現地時間（London）であることを明示", enLondon);
        Assert.Contains("good morning", enLondon);
        string jaLondon = IdleTalkCommand.TimeInstructionText(utc, 0, "ロンドン", "ja");
        Assert.Contains("相手の現地時間（ロンドン）であることを明示", jaLondon);
        Assert.Contains("おはよう", jaLondon);

        // 記憶要約は会話と同じ言語
        string prompt = IdleTalkCommand.BuildSummaryPrompt("BOT", "Alice", "",
            new[] { new ChatMemoryTurn { User = "hi", Assistant = "hello" } });
        Assert.Contains("会話で使われている言語と同じ言語", prompt);
        Assert.DoesNotContain("日本語で要約", prompt);

        // 顔文字記号だけでは日本語判定しない
        Assert.False(IdleTalkCommand.IsJapanese("(^^)"));
        Assert.False(IdleTalkCommand.IsJapanese("hello (^^)"));
        Assert.True(IdleTalkCommand.IsJapanese("こんにちは"));
        Assert.True(IdleTalkCommand.IsJapanese("ｱｲｳ"));
    }
}
