using System.Text.RegularExpressions;
using SecondBot.Client;

// 説明書ノートカードの言語判別・明示要求・ファイル優先順位。
public static class NotecardLanguageTests {
    public static void Run() {
        // 言語判別: 日本語文字があれば日本語、それ以外は英語
        Assert.Equal("ja", NotecardLanguage.Detect("立川君マニュアルください"));
        Assert.Equal("ja", NotecardLanguage.Detect("説明書ちょうだい"));
        Assert.Equal("ja", NotecardLanguage.Detect("マニュアル"));
        Assert.Equal("en", NotecardLanguage.Detect("tachikawa manual please"));
        Assert.Equal("en", NotecardLanguage.Detect("manual"));
        Assert.Equal("en", NotecardLanguage.Detect("!!! ???"));
        Assert.Equal("en", NotecardLanguage.Detect(""));
        Assert.Equal("en", NotecardLanguage.Detect(null));
        // BOTの呼び名 (漢字) は判別から外す
        Assert.Equal("en", NotecardLanguage.Detect("立川君 manual", "立川君"));
        Assert.Equal("ja", NotecardLanguage.Detect("立川君マニュアル", "立川君"));

        // 明示要求キーワード (同梱言語ファイルで確認)
        var lang = Lang.Load("en", null);
        var jaKeys = lang.Keywords("manualJaCommand");
        var enKeys = lang.Keywords("manualEnCommand");
        Assert.Contains("日本語の説明書", jaKeys);
        Assert.Contains("manual in japanese", jaKeys);
        Assert.Contains("英語の説明書", enKeys);
        Assert.Contains("manual in english", enKeys);
        Assert.Equal("ja", NotecardLanguage.Requested("立川君 日本語の説明書", jaKeys, enKeys));
        Assert.Equal("ja", NotecardLanguage.Requested("manual in japanese please", jaKeys, enKeys));
        Assert.Equal("en", NotecardLanguage.Requested("立川君 英語の説明書", jaKeys, enKeys));
        Assert.Equal("en", NotecardLanguage.Requested("Manual in English", jaKeys, enKeys));
        Assert.Null(NotecardLanguage.Requested("立川君マニュアル", jaKeys, enKeys));
        Assert.Null(NotecardLanguage.Requested("manual", jaKeys, enKeys));

        // ファイル優先順位
        string root = Path.Combine(Path.GetTempPath(),
            "2ndbot-notecard-test-" + Guid.NewGuid().ToString("N"));
        string botDir = Path.Combine(root, "bot");
        string bundledDir = Path.Combine(root, "bundled");
        try {
            Directory.CreateDirectory(botDir);
            Directory.CreateDirectory(bundledDir);
            File.WriteAllText(Path.Combine(bundledDir, "notecard_sample.txt"), "ja sample");
            File.WriteAllText(Path.Combine(bundledDir, "notecard_sample.en.txt"), "en sample");

            // BOTフォルダに無ければ同梱サンプル
            var ja = NotecardLanguage.ResolvePath("ja", botDir, new[] { bundledDir });
            Assert.Equal(Path.Combine(bundledDir, "notecard_sample.txt"), ja.Path);
            Assert.Equal("ja", ja.Language);
            Assert.False(ja.FromBotFolder);
            var en = NotecardLanguage.ResolvePath("en", botDir, new[] { bundledDir });
            Assert.Equal(Path.Combine(bundledDir, "notecard_sample.en.txt"), en.Path);
            Assert.Equal("en", en.Language);

            // BOTフォルダの言語別ファイルが同梱より優先
            File.WriteAllText(Path.Combine(botDir, "notecard.txt"), "ja custom");
            File.WriteAllText(Path.Combine(botDir, "notecard.en.txt"), "en custom");
            ja = NotecardLanguage.ResolvePath("ja", botDir, new[] { bundledDir });
            Assert.Equal(Path.Combine(botDir, "notecard.txt"), ja.Path);
            Assert.True(ja.FromBotFolder);
            en = NotecardLanguage.ResolvePath("en", botDir, new[] { bundledDir });
            Assert.Equal(Path.Combine(botDir, "notecard.en.txt"), en.Path);
            Assert.True(en.FromBotFolder);

            // 希望言語がどこにも無ければもう一方で代替
            File.Delete(Path.Combine(botDir, "notecard.en.txt"));
            File.Delete(Path.Combine(bundledDir, "notecard_sample.en.txt"));
            en = NotecardLanguage.ResolvePath("en", botDir, new[] { bundledDir });
            Assert.Equal(Path.Combine(botDir, "notecard.txt"), en.Path);
            Assert.Equal("ja", en.Language);

            // どちらも無ければ null
            var none = NotecardLanguage.ResolvePath("ja",
                Path.Combine(root, "empty"), new[] { Path.Combine(root, "empty2") });
            Assert.Null(none.Path);
        } finally {
            Directory.Delete(root, true);
        }

        // 相手へ言う文面に内部情報を含めない (issue #168)。
        // 成功・失敗とも日英の定型文で、UUID形式やキー名そのものは出ない。
        var uuidPattern = new Regex(
            "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
        foreach (string code in new[] { "ja", "en" }) {
            foreach (bool success in new[] { true, false }) {
                string text = CreateNotecardCommand.ManualReplyText(
                    lang, code, success, "Tachikawa");
                Assert.False(uuidPattern.IsMatch(text));
                Assert.DoesNotContain("reply.manual", text);
                Assert.DoesNotContain("Exception", text);
                Assert.True(text.Length > 0);
            }
        }
        Assert.Contains("説明書を渡すね",
            CreateNotecardCommand.ManualReplyText(lang, "ja", true, "立川君"));
        Assert.Contains("うまく渡せなかった",
            CreateNotecardCommand.ManualReplyText(lang, "ja", false, "立川君"));
        Assert.Contains("couldn't hand you the manual",
            CreateNotecardCommand.ManualReplyText(lang, "en", false, "Tachikawa"));
        // lang 未指定でも固定文で返る
        Assert.Contains("うまく渡せなかった",
            CreateNotecardCommand.ManualReplyText(null, "ja", false, "立川君"));
        Assert.Contains("couldn't hand you the manual",
            CreateNotecardCommand.ManualReplyText(null, "en", false, "Tachikawa"));
    }
}
