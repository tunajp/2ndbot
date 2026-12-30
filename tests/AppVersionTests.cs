using SecondBot.Client;

// バージョン表示の整形 (issue #202): 版の正は Git タグで、
// 開発版は「タグ+進んだコミット数.ハッシュ」、タグちょうどと
// Source code zip 等のフォールバックは素の X.Y.Z になること。
public static class AppVersionTests {
    public static void Run() {
        // git describe --long 形式
        Assert.Equal("2.1.8", AppVersion.FormatDisplay("v2.1.8-0-ge4319b9", "0.0.0"));
        Assert.Equal("2.1.8+16.ge4319b9", AppVersion.FormatDisplay("v2.1.8-16-ge4319b9", "0.0.0"));
        Assert.Equal("2.1.8+dirty", AppVersion.FormatDisplay("v2.1.8-0-ge4319b9-dirty", "0.0.0"));
        Assert.Equal("2.1.8+16.ge4319b9.dirty",
            AppVersion.FormatDisplay("v2.1.8-16-ge4319b9-dirty", "0.0.0"));
        // ハッシュが長くても7文字へ短縮し、小文字に揃える
        Assert.Equal("2.1.8+3.gabcdef0",
            AppVersion.FormatDisplay("v2.1.8-3-gABCDEF0123456789", "0.0.0"));
        // v なしでも読める
        Assert.Equal("2.1.8+1.g1234567", AppVersion.FormatDisplay("2.1.8-1-g1234567", "0.0.0"));

        // 素の版 (リリース / csproj フォールバック)
        Assert.Equal("2.1.9", AppVersion.FormatDisplay("2.1.9", "0.0.0"));

        // SDK 形式 X.Y.Z+<フルハッシュ> は短縮する
        Assert.Equal("2.1.8+e4319b9",
            AppVersion.FormatDisplay("2.1.8+e4319b92778a4839d45fd09a4d6b17f1d56e0f0e", "0.0.0"));

        // 読めない形・空は fallback へ倒す
        Assert.Equal("2.1.8", AppVersion.FormatDisplay(null, "2.1.8"));
        Assert.Equal("2.1.8", AppVersion.FormatDisplay("", "2.1.8"));
        Assert.Equal("2.1.8", AppVersion.FormatDisplay("  ", "2.1.8"));
        Assert.Equal("2.1.8", AppVersion.FormatDisplay("unknown", "2.1.8"));
        Assert.Equal("2.1.8", AppVersion.FormatDisplay("v2.1-3-g1234567", "2.1.8"));
        Assert.Equal("2.1.8", AppVersion.FormatDisplay("2.1.8-beta", "2.1.8"));
    }
}
