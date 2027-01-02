using SecondBot.Client;

// テレポート失敗時の返答文の選択と、診断ログ用に生のシステム文を
// 安全化する処理 (issue #222)。生のシステム文は相手への返答に
// 含めず、言語ファイルの定型文 (日英) で返す。
public static class TeleportCommandTests {
    public static void Run() {
        string ja = """{"reply":{"teleport_failed":"カスタム日本語の失敗文","teleport_usage":"カスタム日本語の使い方 goto sim/x/y/z"}}""";
        string en = """{"reply":{"teleport_failed":"custom english failure text","teleport_usage":"custom english usage goto sim/x/y/z"}}""";
        var langEn = Lang.FromJson("en", ja, en);
        var langJa = Lang.FromJson("ja", ja);

        // lang のキーが優先される (相手の言語ごと)
        Assert.Equal("カスタム日本語の失敗文",
            TeleportCommand.FailedReplyText(langJa, "ja"));
        Assert.Equal("custom english failure text",
            TeleportCommand.FailedReplyText(langEn, "en"));
        Assert.Equal("カスタム日本語の使い方 goto sim/x/y/z",
            TeleportCommand.UsageReplyText(langJa, "ja"));
        Assert.Equal("custom english usage goto sim/x/y/z",
            TeleportCommand.UsageReplyText(langEn, "en"));

        // lang 未指定では日英の固定文フォールバック
        Assert.Contains("行けなかった",
            TeleportCommand.FailedReplyText(null, "ja"));
        Assert.Contains("couldn't go there",
            TeleportCommand.FailedReplyText(null, "en"));
        Assert.Contains("goto sim/x/y/z",
            TeleportCommand.UsageReplyText(null, "ja"));
        Assert.Equal("Usage: goto sim/x/y/z",
            TeleportCommand.UsageReplyText(null, "en"));

        // キーが無い lang でも固定文へ落ち、キー名そのものは出ない
        var empty = Lang.FromJson("ja", """{"reply":{}}""");
        Assert.Contains("行けなかった",
            TeleportCommand.FailedReplyText(empty, "ja"));
        Assert.Contains("couldn't go there",
            TeleportCommand.FailedReplyText(empty, "en"));
        Assert.DoesNotContain("reply.teleport_failed",
            TeleportCommand.FailedReplyText(empty, "ja"));
        Assert.DoesNotContain("reply.teleport_usage",
            TeleportCommand.UsageReplyText(empty, "en"));

        // 同梱言語ファイルに新キーが日英とも入っている
        var bundledJa = Lang.Load("ja", null);
        Assert.Contains("行けなかった", bundledJa.GetFor("ja", "reply.teleport_failed"));
        Assert.Contains("couldn't go there", bundledJa.GetFor("en", "reply.teleport_failed"));
        Assert.Contains("goto sim/x/y/z", bundledJa.GetFor("ja", "reply.teleport_usage"));
        Assert.Contains("goto sim/x/y/z", bundledJa.GetFor("en", "reply.teleport_usage"));

        // 生のシステム文が返答文に含まれることはない
        string rawMessage = "Teleport failed: Unable to connect to simulator raw-system-detail-123";
        foreach (string code in new[] { "ja", "en" }) {
            string text = TeleportCommand.FailedReplyText(langEn, code);
            Assert.DoesNotContain("raw-system-detail-123", text);
            Assert.DoesNotContain(rawMessage, text);
            Assert.DoesNotContain("Teleport failed:", text);
        }

        // 返答言語の決定: 発言判定が優先、無ければ BOT の設定言語、
        // lang 自体が無ければ日本語
        Assert.Equal("en", TeleportCommand.ResolveReplyLanguage(langJa, "en"));
        Assert.Equal("en", TeleportCommand.ResolveReplyLanguage(langEn, null));
        Assert.Equal("en", TeleportCommand.ResolveReplyLanguage(langEn, ""));
        Assert.Equal("ja", TeleportCommand.ResolveReplyLanguage(null, null));

        // ログ安全化: 制御文字は空白へ、長さは上限で切る
        Assert.Equal("line1 line2 tab here",
            TeleportCommand.SanitizeLogReason("line1\nline2\ttab here"));
        Assert.Equal("", TeleportCommand.SanitizeLogReason(null));
        Assert.Equal("", TeleportCommand.SanitizeLogReason(""));
        Assert.Equal("", TeleportCommand.SanitizeLogReason("\n\r\t"));
        string longText = new string('a', 500);
        Assert.Equal(200, TeleportCommand.SanitizeLogReason(longText).Length);
        Assert.Equal(10, TeleportCommand.SanitizeLogReason(longText, 10).Length);
        Assert.DoesNotContain("\n",
            TeleportCommand.SanitizeLogReason("a\nb\rc\u0001d"));
    }
}
