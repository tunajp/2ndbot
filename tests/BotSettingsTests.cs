using SecondBot.Client;

// .settings.xml の解析と差分判定 (BOT動的追加・削除・更新) のテスト。
public static class BotSettingsTests {
    private static string Xml(params string[] bots) =>
        "<settings>" + string.Concat(bots) + "</settings>";

    private static string Bot(string first, string last, string password = "pw",
            string nickname = "nick", string extra = "") =>
        "<bot><firstname>" + first + "</firstname><lastname>" + last + "</lastname>"
        + "<password>" + password + "</password><nickname>" + nickname + "</nickname>"
        + "<owner>owner-uuid</owner>" + extra + "</bot>";

    private static void Assert(bool condition, string message) {
        if (!condition) throw new Exception("BotSettingsTests: " + message);
    }

    private static void AssertThrows(string xml, string message) {
        try {
            BotSettings.Parse(xml);
        } catch {
            return;
        }
        throw new Exception("BotSettingsTests: 例外が投げられなかった: " + message);
    }

    public static void Run() {
        // 基本の解析と既定値
        var one = BotSettings.Parse(Xml(Bot("Alpha", "Resident")));
        // 既存ファイルと .settings_sample.xml の <bots> ルートも受け付ける
        Assert(BotSettings.Parse("<bots>" + Bot("Alpha", "Resident") + "</bots>").Count == 1,
            "<bots>ルートを受け付ける");
        AssertThrows("<config>" + Bot("Alpha", "Resident") + "</config>",
            "未知のルートは拒否");
        Assert(one.Count == 1 && one[0].Start == "last", "既定のstartはlast");
        Assert(one[0].Key == "alpha_resident", "キーは小文字化");
        Assert(one[0].IntentMode == "tag", "意図判定は既定で追加APIを使わない");
        Assert(BotSettings.Parse(Xml(Bot("Alpha", "Resident", extra: "<intent_mode>auto</intent_mode>")))[0].IntentMode == "auto",
            "判定AIモードを設定できる");
        AssertThrows(Xml(Bot("Alpha", "Resident", extra: "<intent_mode>invalid</intent_mode>")),
            "不正な判定モードは拒否");

        // 追加・削除・変更・無変更の差分
        var before = BotSettings.Parse(Xml(
            Bot("Alpha", "Resident"), Bot("Beta", "Resident"), Bot("Gamma", "Resident")));
        var after = BotSettings.Parse(Xml(
            Bot("Alpha", "Resident"),
            Bot("Beta", "Resident", password: "new-pw"),
            Bot("Delta", "Resident")));
        var diff = BotSettings.Diff(before, after);
        Assert(diff.Added.Count == 1 && diff.Added[0].Firstname == "Delta", "追加はDelta");
        Assert(diff.Removed.Count == 1 && diff.Removed[0].Firstname == "Gamma", "削除はGamma");
        Assert(diff.Changed.Count == 1 && diff.Changed[0].Firstname == "Beta", "変更はBeta");

        // 同じ内容なら差分なし
        var same = BotSettings.Diff(before, BotSettings.Parse(Xml(
            Bot("Alpha", "Resident"), Bot("Beta", "Resident"), Bot("Gamma", "Resident"))));
        Assert(same.Added.Count == 0 && same.Removed.Count == 0 && same.Changed.Count == 0,
            "同一内容は差分なし");

        // firstnameは設定に無くても常に呼び名 (先頭は設定の先頭のまま)
        var jpOnly = BotSettings.Parse(Xml(Bot("Tuna", "Tachikawa", nickname: "立川君")));
        Assert(jpOnly[0].NicknameList[0] == "立川君", "先頭は設定の呼び名");
        Assert(jpOnly[0].NicknameList.Contains("tuna"), "firstnameが呼び名に入る");
        Assert(jpOnly[0].NicknameList.Contains("tuna tachikawa"), "フルネームも呼び名に入る");

        // lastnameがResidentならフルネームは入れない。重複もしない
        var resident = BotSettings.Parse(Xml(Bot("Alpha", "Resident", nickname: "alpha")));
        Assert(resident[0].NicknameList.Count == 1, "Residentはフルネームなし・重複なし");

        // nickname要素は複数書ける (前後空白は取り除く)
        var multi = BotSettings.Parse(Xml(
            "<bot><firstname>Alpha</firstname><lastname>Resident</lastname>"
            + "<password>pw</password><nickname> あるふぁ </nickname>"
            + "<nickname>Al</nickname><owner>owner-uuid</owner></bot>"));
        Assert(multi[0].NicknameList.Contains("あるふぁ")
            && multi[0].NicknameList.Contains("al")
            && multi[0].NicknameList.Contains("alpha"), "複数nickname＋firstname");

        // ニックネーム変更も変更として検出
        var nickDiff = BotSettings.Diff(one,
            BotSettings.Parse(Xml(Bot("Alpha", "Resident", nickname: "other"))));
        Assert(nickDiff.Changed.Count == 1, "ニックネーム変更を検出");

        // 壊れたXML・必須項目欠け・重複は例外 (呼び出し側で現状維持)
        AssertThrows("<settings><bot>", "壊れたXML");
        AssertThrows(Xml("<bot><firstname>Alpha</firstname></bot>"), "必須項目欠け");
        AssertThrows(Xml(Bot("Alpha", "Resident"), Bot("alpha", "RESIDENT")), "重複BOT");

        // 空 (全BOT削除) は正当な設定として通る
        Assert(BotSettings.Parse(Xml()).Count == 0, "空の設定は通る");
    }
}
