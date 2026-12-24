using SecondBot.Client;

// 言語ファイル基盤: 読み込み・日本語フォールバック・キー欠け・
// コマンドキーワードの和集合。
public static class LangTests {
    public static void Run() {
        string ja = """{"setup":{"intro":"質問に答えてね"},"reply":{"version":"{0}はバージョン{1}だよ"},"commands":{"exitCommand":["終了","exit"]}}""";
        string en = """{"setup":{"intro":"Answer the questions"},"commands":{"exitCommand":["quit"]}}""";

        // 英語選択: 英語キー優先、欠けたキーは日本語へフォールバック
        var langEn = Lang.FromJson("en", ja, en);
        Assert.Equal("Answer the questions", langEn.Get("setup.intro"));
        Assert.Equal("ボクはバージョン2.0.0だよ", langEn.Format("reply.version", "ボク", "2.0.0"));

        // キーがどこにも無ければキー自体を返す
        Assert.Equal("reply.nothing", langEn.Get("reply.nothing"));

        // コマンドキーワードは和集合 (英語設定でも日本語が効く)
        var exit = langEn.Keywords("exitCommand");
        Assert.Contains("終了", exit);
        Assert.Contains("exit", exit);
        Assert.Contains("quit", exit);
        Assert.Empty(langEn.Keywords("noSuchCommand"));

        // 言語コード正規化
        Assert.Equal("ja", Lang.Normalize(null));
        Assert.Equal("ja", Lang.Normalize(""));
        Assert.Equal("ja", Lang.Normalize("日本語"));
        Assert.Equal("en", Lang.Normalize("EN"));
        Assert.Equal("en", Lang.Normalize("english"));
        Assert.Equal("fr", Lang.Normalize("fr"));

        // 同梱ファイルが実際に読めて、主要キーが揃っている
        var bundled = Lang.Load("en", null);
        Assert.Equal("Answer the questions to create .settings.xml. Press Enter for the default value.",
            bundled.Get("setup.intro"));
        Assert.Contains("終了", bundled.Keywords("exitCommand"));
        Assert.Contains("quit", bundled.Keywords("exitCommand"));
        Assert.Contains("巡回再開", bundled.Keywords("patrolResumeCommand"));
        Assert.Contains("patrol start", bundled.Keywords("patrolResumeCommand"));

        // 日本語既定の文面は従来どおり
        var bundledJa = Lang.Load(null, null);
        Assert.Equal("ごめん、今ちょっと考えがまとまらないや。もう一回言ってくれる？",
            bundledJa.Get("reply.apology"));

        // 入口判定キーワード (issue #130): 日本語BOTでも英語が効く和集合
        Assert.Contains("関係を解消", bundledJa.Keywords("forgetMeCommand"));
        Assert.Contains("forget me", bundledJa.Keywords("forgetMeCommand"));
        Assert.Contains("何ができる", bundledJa.Keywords("manualAskCommand"));
        Assert.Contains("what can you do", bundledJa.Keywords("manualAskCommand"));
        Assert.True(IdleTalkCommand.ContainsKeyword(
            "Tachikawa, please forget me", bundledJa.Keywords("forgetMeCommand")));
        Assert.True(IdleTalkCommand.ContainsKeyword(
            "立川君、関係を解消して", bundledJa.Keywords("forgetMeCommand")));
        Assert.True(IdleTalkCommand.ContainsKeyword(
            "What can you do?", bundledJa.Keywords("manualAskCommand")));
        Assert.True(IdleTalkCommand.ContainsKeyword(
            "何ができるの？", bundledJa.Keywords("manualAskCommand")));
        Assert.False(IdleTalkCommand.ContainsKeyword(
            "hello, nice weather", bundledJa.Keywords("forgetMeCommand")));
        Assert.False(IdleTalkCommand.ContainsKeyword(
            "こんにちは", bundledJa.Keywords("manualAskCommand")));

        // 相手言語で返す定型文 (選択言語が日本語でも英語分が引ける)
        Assert.Contains("記憶は消した", bundledJa.GetFor("ja", "reply.memory_cleared"));
        Assert.Contains("erased my memory", bundledJa.GetFor("en", "reply.memory_cleared"));
        Assert.Contains("会話の準備", bundledJa.GetFor("ja", "reply.no_api_key"));
        Assert.Contains("not set up to chat", bundledJa.GetFor("en", "reply.no_api_key"));
        Assert.DoesNotContain("apikey", bundledJa.GetFor("en", "reply.no_api_key"));

        // BOTフォルダの lang/<言語>.json が同梱版より優先される
        string dir = Path.Combine(Path.GetTempPath(), "2ndbot-lang-test-" + Guid.NewGuid().ToString("N"));
        try {
            Directory.CreateDirectory(Path.Combine(dir, "lang"));
            File.WriteAllText(Path.Combine(dir, "lang", "en.json"),
                """{"reply":{"apology":"custom sorry"}}""");
            var overridden = Lang.Load("en", dir);
            Assert.Equal("custom sorry", overridden.Get("reply.apology"));
            // 上書きファイルに無いキーは同梱英語のまま
            Assert.Equal("Answer the questions to create .settings.xml. Press Enter for the default value.",
                overridden.Get("setup.intro"));
        } finally {
            Directory.Delete(dir, true);
        }

        // 抽出パターンのi18n化: BOTフォルダに lang/fr.json を足すだけで
        // (選択言語は日本語のまま) フランス語の発言からも拾える。
        // 配列・数値表は全言語ファイル分の和集合になる。
        string frDir = Path.Combine(Path.GetTempPath(), "2ndbot-lang-fr-" + Guid.NewGuid().ToString("N"));
        try {
            Directory.CreateDirectory(Path.Combine(frDir, "lang"));
            File.WriteAllText(Path.Combine(frDir, "lang", "fr.json"), """
            {
              "extract": {
                "birthdayForget": ["oublie mon anniversaire"],
                "birthdayDayMonth": ["mon anniversaire est le (\\d{1,2})/(\\d{1,2})"],
                "birthdayDayMonthName": ["mon anniversaire est le (\\d{1,2}) ([a-z]+)"],
                "monthNames": { "decembre": 12 },
                "timezoneForget": ["oublie mon fuseau horaire"],
                "cityResidence": ["j'habite a {city}"],
                "cities": { "lyon": 60 },
                "periodPatterns": ["c'est le {period} ici"],
                "periods": { "matin": 8 }
              }
            }
            """);
            var withFr = Lang.Load("ja", frDir);
            var jst = new DateTime(2026, 12, 24, 12, 0, 0);
            // 日/月順・日+月名のどちらでも読める
            Assert.Equal((12, 24), BirthdayParser.Parse("mon anniversaire est le 24/12", jst, withFr));
            Assert.Equal((12, 24), BirthdayParser.Parse("mon anniversaire est le 24 decembre", jst, withFr));
            Assert.True(BirthdayParser.IsForgetRequest("oublie mon anniversaire", withFr));
            Assert.True(TimezoneParser.IsForgetRequest("oublie mon fuseau horaire", withFr));
            // 都市名表・時間帯の語も言語ファイル側から効く
            var utcNow = new DateTime(2026, 12, 24, 10, 0, 0);
            Assert.Equal((60, "lyon"), TimezoneParser.Parse("j'habite a lyon", utcNow, withFr));
            Assert.Equal((-120, "UTC-2"), TimezoneParser.Parse("c'est le matin ici", utcNow, withFr));
            // 既存の日英も和集合のまま効く
            Assert.Equal((12, 24), BirthdayParser.Parse("私の誕生日は12月24日だよ", jst, withFr));
            Assert.Equal((12, 24), BirthdayParser.Parse("my birthday is December 24", jst, withFr));
            Assert.Equal((0, "ロンドン"), TimezoneParser.Parse("ロンドンに住んでるよ", utcNow, withFr));
        } finally {
            Directory.Delete(frDir, true);
        }
    }
}
