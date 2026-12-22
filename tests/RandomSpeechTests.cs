using SecondBot.Client;

// ランダム発言の設定・言語別既定・話題提供文・周囲言語判定・
// フィード解析・URL検証のテスト。
public static class RandomSpeechTests {
    public static void Run() {
        var random = new Random(42);
        var item = new RandomSpeechItem("面白い記事", "https://example.com/a");

        // 既定ソース: 日本語ははてぶ/togetter、英語は国際ソース。
        var defaults = new RandomSpeechConfig();
        Assert.Contains(defaults.SourcesFor("ja"), s => s.Name == "hatena");
        Assert.Contains(defaults.SourcesFor("ja"), s => s.Name == "togetter");
        Assert.Contains(defaults.SourcesFor("en"), s => s.Name == "hackernews");
        Assert.Contains(defaults.SourcesFor("en"), s => s.Name == "bbc-world");
        // reddit RSS は終了済みなので既定に入れない。
        Assert.DoesNotContain(defaults.SourcesFor("en"),
            s => s.Url.Contains("reddit"));
        // 未知の言語は日本語既定へ。
        Assert.Equal("hatena", defaults.SourcesFor("fr")[0].Name);

        // 既定テンプレートはリンクを含まない話題提供型。
        for (int i = 0; i < 20; i++) {
            string ja = defaults.BuildMessage("ja", item, "hatena", random);
            Assert.Contains("面白い記事", ja);
            Assert.DoesNotContain("https://", ja);
            string en = defaults.BuildMessage("en",
                new RandomSpeechItem("Interesting story", "https://example.com/b"),
                "hackernews", random);
            Assert.Contains("Interesting story", en);
            Assert.DoesNotContain("https://", en);
        }
        // リンクは要求時にだけ出す文で渡す。
        Assert.Contains("https://example.com/a",
            defaults.BuildLinkMessage("ja", item, "hatena", random));
        Assert.Contains("https://example.com/a",
            defaults.BuildLinkMessage("en", item, "hatena", random));
        Assert.NotEmpty(defaults.BuildLinkNoneMessage("ja", random));
        Assert.NotEmpty(defaults.BuildLinkNoneMessage("en", random));

        // 設定JSON: 言語別ソースとテンプレートの上書き。
        var config = RandomSpeechConfig.FromJson("""
            {
              "sources": {
                "ja": [ { "name": "mine", "url": "https://example.com/feed.rss", "weight": 2 } ],
                "en": [ "https://example.org/rss" ]
              },
              "templates": { "ja": [ "話題: {title} ({source})" ] }
            }
            """);
        Assert.Equal("mine", config.SourcesFor("ja")[0].Name);
        Assert.Equal(2, config.SourcesFor("ja")[0].Weight);
        Assert.Equal("example.org", config.SourcesFor("en")[0].Name);
        Assert.Equal("話題: 面白い記事 (mine)",
            config.BuildMessage("ja", item, "mine", random));
        // 上書きしていない英語テンプレートは既定のまま。
        Assert.DoesNotContain("https://",
            config.BuildMessage("en", item, "mine", random));

        // sources が配列なら両言語共通。
        var common = RandomSpeechConfig.FromJson(
            """{ "sources": [ { "name": "only", "url": "https://example.net/rss" } ] }""");
        Assert.Equal("only", common.SourcesFor("ja")[0].Name);
        Assert.Equal("only", common.SourcesFor("en")[0].Name);

        // 不正なURLのソースは捨てる (SSRF対策)。
        var rejected = RandomSpeechConfig.FromJson("""
            { "sources": { "ja": [
              { "name": "local", "url": "http://localhost:8080/feed" },
              { "name": "private", "url": "http://192.168.1.1/feed" },
              { "name": "file", "url": "file:///etc/passwd" },
              { "name": "ok", "url": "https://example.com/rss" }
            ] } }
            """);
        Assert.Single(rejected.SourcesFor("ja"));
        Assert.Equal("ok", rejected.SourcesFor("ja")[0].Name);

        // URL検証。
        Assert.True(RandomSpeechFeed.IsAllowedUrl("https://example.com/rss"));
        Assert.False(RandomSpeechFeed.IsAllowedUrl("http://127.0.0.1/rss"));
        Assert.False(RandomSpeechFeed.IsAllowedUrl("http://10.0.0.5/rss"));
        Assert.False(RandomSpeechFeed.IsAllowedUrl("http://[::1]/rss"));
        Assert.False(RandomSpeechFeed.IsAllowedUrl("ftp://example.com/rss"));
        Assert.False(RandomSpeechFeed.IsAllowedUrl("not a url"));

        // 周囲言語判定: 英語中心→en、日本語中心→ja、同数・無し・古い→既定。
        var now = new DateTime(2026, 12, 23, 12, 0, 0);
        Assert.Equal("en", RandomSpeechAudience.DetectLanguage(
            new[] { "Alice: hello there", "Bob: nice place" },
            now.AddMinutes(-5), now, "ja"));
        Assert.Equal("ja", RandomSpeechAudience.DetectLanguage(
            new[] { "Alice: こんにちは", "Bob: いい場所だね" },
            now.AddMinutes(-5), now, "en"));
        Assert.Equal("ja", RandomSpeechAudience.DetectLanguage(
            new[] { "Alice: hello", "Bob: こんにちは" },
            now.AddMinutes(-5), now, "ja"));
        Assert.Equal("en", RandomSpeechAudience.DetectLanguage(
            Array.Empty<string>(), now.AddMinutes(-5), now, "en"));
        Assert.Equal("ja", RandomSpeechAudience.DetectLanguage(
            new[] { "Alice: hello there" }, now.AddHours(-2), now, "ja"));
        // 名前に漢字があっても本文で判定する。
        Assert.Equal("en", RandomSpeechAudience.DetectLanguage(
            new[] { "立川君: hello everyone" }, now.AddMinutes(-1), now, "ja"));

        // 直近話題の保持と期限。
        var last = new LastRandomTopic();
        Assert.False(last.TryGet(now, TimeSpan.FromHours(2),
            out _, out _, out _));
        last.Offer(item, "hatena", "ja", now);
        Assert.True(last.TryGet(now.AddMinutes(30), TimeSpan.FromHours(2),
            out var got, out string sourceName, out string topicLanguage));
        Assert.Equal("https://example.com/a", got!.Link);
        Assert.Equal("hatena", sourceName);
        Assert.Equal("ja", topicLanguage);
        Assert.False(last.TryGet(now.AddHours(3), TimeSpan.FromHours(2),
            out _, out _, out _));

        // フィード解析: RSS 2.0 / RSS 1.0 / Atom。
        var rss2 = RandomSpeechFeed.ParseFeedItems("""
            <rss version="2.0"><channel>
              <item><title>Story A</title><link>https://example.com/a</link></item>
              <item><title>Bad scheme</title><link>secondlife:///place</link></item>
            </channel></rss>
            """);
        Assert.Single(rss2);
        Assert.Equal("Story A", rss2[0].Title);

        var rss1 = RandomSpeechFeed.ParseFeedItems("""
            <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"
                     xmlns="http://purl.org/rss/1.0/">
              <item><title>記事B</title><link>https://example.jp/b</link></item>
            </rdf:RDF>
            """);
        Assert.Single(rss1);
        Assert.Equal("記事B", rss1[0].Title);

        var atom = RandomSpeechFeed.ParseFeedItems("""
            <feed xmlns="http://www.w3.org/2005/Atom">
              <entry><title>Entry C</title>
                <link rel="self" href="https://example.com/self"/>
                <link rel="alternate" href="https://example.com/c"/>
              </entry>
            </feed>
            """);
        Assert.Single(atom);
        Assert.Equal("https://example.com/c", atom[0].Link);

        // DTD付きXMLは拒否される (XXE対策)。
        Assert.ThrowsAny<Exception>(() => RandomSpeechFeed.ParseFeedItems("""
            <?xml version="1.0"?>
            <!DOCTYPE rss [ <!ENTITY xxe SYSTEM "file:///etc/passwd"> ]>
            <rss version="2.0"><channel>
              <item><title>&xxe;</title><link>https://example.com/x</link></item>
            </channel></rss>
            """));

        // タイトルのサニタイズ: 制御文字除去と長さ制限。
        Assert.Equal("a b", RandomSpeechConfig.SanitizeTitle("a\nb"));
        string longTitle = RandomSpeechConfig.SanitizeTitle(new string('あ', 300));
        Assert.True(longTitle.Length <= 141);
    }
}
