using System.Reflection;

namespace SecondBot.Client {
    // アプリとデータ形式のバージョン。
    // アプリの版は 2ndbot.csproj の <Version> で一元管理し、ここでは
    // アセンブリ情報から読む（二重管理しない）。
    // 大型アップデートでデータ移行が必要になったら DataVersion を上げ、
    // BotData のマイグレーション手順を1つ追加する。
    public static class AppVersion {
        public static string Version { get; } = ReadVersion();

        private static string ReadVersion() {
            Assembly asm = typeof(AppVersion).Assembly;
            string? info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info)) {
                // SDK が付ける "+<コミットハッシュ>" は表示から除く
                int plus = info.IndexOf('+');
                return plus >= 0 ? info[..plus] : info;
            }
            return asm.GetName().Version?.ToString(3) ?? "0.0.0";
        }

        // データ形式の版。0 = 旧配置 (実行ファイル直下)、1 = BOTごとのフォルダ分離
        public const int DataVersion = 1;
    }
}
