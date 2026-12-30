using System.Reflection;
using System.Text.RegularExpressions;

namespace SecondBot.Client {
    // アプリとデータ形式のバージョン。
    //
    // アプリの版の正は Git タグ (vX.Y.Z)。ビルド時に csproj のターゲットが
    // `git describe --tags --long --dirty` の結果を InformationalVersion へ
    // 埋め込み、ここで表示用に整形する:
    //   タグちょうど        "2.1.8"
    //   タグから16コミット  "2.1.8+16.ge4319b9"
    //   未コミット変更あり  末尾に ".dirty" が付く
    // Git 履歴が無い場所 (Source code zip 等) でビルドした場合は
    // csproj の <Version> がそのまま入る。リリース時にワークフローが
    // <Version> をタグへ合わせてコミットするので、表示はずれない。
    // 表示は起動ログ・--version・バージョン確認の返事・説明書の
    // {version} すべてここを通す (相談時に表示を聞けば版が分かる)。
    //
    // 大型アップデートでデータ移行が必要になったら DataVersion を上げ、
    // BotData のマイグレーション手順を1つ追加する。
    public static class AppVersion {
        public static string Version { get; } = ReadVersion();

        private static string ReadVersion() {
            Assembly asm = typeof(AppVersion).Assembly;
            string? info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            string fallback = asm.GetName().Version?.ToString(3) ?? "0.0.0";
            return FormatDisplay(info, fallback);
        }

        // InformationalVersion (git describe 形式 / 素の X.Y.Z /
        // SDK 形式 X.Y.Z+<フルハッシュ>) を表示用に整形する。
        // 読めない形は fallback (アセンブリ版) へ倒す。
        internal static string FormatDisplay(string? informational, string fallback) {
            if (string.IsNullOrWhiteSpace(informational)) return fallback;
            string text = informational.Trim();

            // git describe --long: v2.1.8-16-ge4319b9 / v2.1.8-0-ge4319b9-dirty
            Match describe = Regex.Match(text,
                @"^v?(\d+\.\d+\.\d+)-(\d+)-g([0-9a-fA-F]{7,40})(-dirty)?$");
            if (describe.Success) {
                string version = describe.Groups[1].Value;
                long ahead = long.Parse(describe.Groups[2].Value);
                string hash = describe.Groups[3].Value[..7].ToLowerInvariant();
                bool dirty = describe.Groups[4].Success;
                if (ahead == 0) {
                    return dirty ? version + "+dirty" : version;
                }
                return version + "+" + ahead + ".g" + hash + (dirty ? ".dirty" : "");
            }

            // 素の版 (リリース / csproj フォールバック)
            if (Regex.IsMatch(text, @"^\d+\.\d+\.\d+$")) return text;

            // SDK 形式: 2.1.8+<フルコミットハッシュ> は短縮して出す
            Match sdk = Regex.Match(text, @"^(\d+\.\d+\.\d+)\+([0-9a-fA-F]{7,40})$");
            if (sdk.Success) {
                return sdk.Groups[1].Value + "+" + sdk.Groups[2].Value[..7].ToLowerInvariant();
            }

            return fallback;
        }

        // データ形式の版。0 = 旧配置 (実行ファイル直下)、1 = BOTごとのフォルダ分離
        public const int DataVersion = 1;
    }
}
