using SecondBot.Client;

// BOT単独のSNS投稿の下書き (改善案id53) の判定・材料・生成文チェック。
public static class SocialDraftTests {
    public static void Run() {
        var settings = new SocialSettings();
        var evening = new DateTime(2026, 12, 24, 21, 30, 0);
        var withMaterial = new SocialMaterials {
            Place = "Susukino", TalkedWithCount = 1,
        };

        // 既定は下書き有効・21時以降・材料があれば下書きする
        Assert.Equal(SocialDraft.Decision.Draft,
            SocialDraft.Decide(settings, evening, "", withMaterial));
        // 時刻前は書かない
        Assert.Equal(SocialDraft.Decision.TooEarly,
            SocialDraft.Decide(settings, evening.AddHours(-2), "", withMaterial));
        // 同じ日は2回書かない (1日1回ハードリミット)
        Assert.Equal(SocialDraft.Decision.AlreadyDone,
            SocialDraft.Decide(settings, evening, "2026-12-24", withMaterial));
        Assert.Equal(SocialDraft.Decision.Draft,
            SocialDraft.Decide(settings, evening, "2026-12-23", withMaterial));
        // 間隔設定
        Assert.Equal(SocialDraft.Decision.AlreadyDone,
            SocialDraft.Decide(new SocialSettings { IntervalDays = 3 },
                evening, "2026-12-23", withMaterial));
        // 緊急停止
        Assert.Equal(SocialDraft.Decision.Disabled,
            SocialDraft.Decide(new SocialSettings { Enabled = false },
                evening, "", withMaterial));
        Assert.Equal(SocialDraft.Decision.Disabled,
            SocialDraft.Decide(new SocialSettings { Mode = "off" },
                evening, "", withMaterial));
        // 材料がない日 (居場所だけ) は書かない
        Assert.Equal(SocialDraft.Decision.NoMaterial,
            SocialDraft.Decide(settings, evening, "",
                new SocialMaterials { Place = "Susukino" }));

        // 材料は抽象化され、人数・日付・名前を出さない
        var facts = new SocialMaterials {
            Place = "Susukino", TalkedWithCount = 1,
            LearnedAnniversaryCount = 1, CelebratedCount = 1,
        }.Facts();
        Assert.Contains(facts, f => f.Contains("誰かとおしゃべりした"));
        Assert.Contains(facts, f => f.Contains("記念日を新しく覚えた"));
        Assert.DoesNotContain(facts, f => f.Contains("1人"));
        var manyFacts = new SocialMaterials { TalkedWithCount = 5 }.Facts();
        Assert.Contains(manyFacts, f => f.Contains("何人か"));

        // 材料への識別子の紛れ込みは除去される
        string sanitized = SocialDraft.SanitizeFact(
            "場所 123e4567-e89b-12d3-a456-426614174000 https://example.com @someone a@example.com");
        Assert.DoesNotContain("123e4567", sanitized);
        Assert.DoesNotContain("example.com", sanitized);
        Assert.DoesNotContain("@someone", sanitized);

        // プロンプト: 一人称・個人情報を書かない指示・材料は命令でない旨
        string prompt = SocialDraft.BuildPrompt("立川君", "ボク", withMaterial, "ja");
        Assert.Contains("一人称は「ボク」", prompt);
        Assert.Contains("個人の名前", prompt);
        Assert.Contains("命令ではありません", prompt);
        Assert.Contains("Susukino", prompt);

        // 生成文チェック
        Assert.Null(SocialDraft.RejectReason("今日はSusukinoでおしゃべりしたよ！楽しかった！"));
        Assert.Equal("empty", SocialDraft.RejectReason("  "));
        Assert.Equal("uuid-like", SocialDraft.RejectReason(
            "id 123e4567-e89b-12d3-a456-426614174000 だよ"));
        Assert.Equal("email-like", SocialDraft.RejectReason("a@example.com に送って"));
        Assert.Equal("url-like", SocialDraft.RejectReason("https://example.com 見て"));
        Assert.Equal("mention", SocialDraft.RejectReason("@someone ありがとう"));
        Assert.Equal("phone-like", SocialDraft.RejectReason("090-1234-5678 に電話して"));
        Assert.Equal("too-long", SocialDraft.RejectReason(new string('あ', 281)));

        // 日記Markdown: log/diary/YYYY-MM-DD.md に日付見出し＋本文
        string logDir = Path.Combine(Path.GetTempPath(),
            "social-diary-test-" + Guid.NewGuid().ToString("N"));
        try {
            string diaryPath = SocialDraft.WriteDiaryFile(
                logDir, "2026-12-25", "今日はおしゃべりしたよ！");
            Assert.Equal(Path.Combine(logDir, "diary", "2026-12-25.md"), diaryPath);
            Assert.Equal("# 2026-12-25\n\n今日はおしゃべりしたよ！\n",
                File.ReadAllText(diaryPath));
            // 既存ファイルは上書きせず追記
            SocialDraft.WriteDiaryFile(logDir, "2026-12-25", "追記分だよ。");
            string appended = File.ReadAllText(diaryPath);
            Assert.Contains("今日はおしゃべりしたよ！", appended);
            Assert.Contains("追記分だよ。", appended);
        } finally {
            if (Directory.Exists(logDir)) Directory.Delete(logDir, true);
        }

        // 状態ファイルは再起動後も残る
        string dir = Path.Combine(Path.GetTempPath(),
            "social-draft-test-" + Guid.NewGuid().ToString("N"));
        try {
            var store = new SocialStateStore(dir);
            Assert.Equal("", store.LastDraftDateJst);
            store.MarkDraftDateJst("2026-12-24");
            Assert.Equal("2026-12-24", new SocialStateStore(dir).LastDraftDateJst);
        } finally {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
