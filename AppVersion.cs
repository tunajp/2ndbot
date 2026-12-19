namespace SecondBot.Client {
    // アプリとデータ形式のバージョン。
    // 大型アップデートでデータ移行が必要になったら DataVersion を上げ、
    // BotData のマイグレーション手順を1つ追加する。
    public static class AppVersion {
        public const string Version = "2.0.0";
        // データ形式の版。0 = 旧配置 (実行ファイル直下)、1 = BOTごとのフォルダ分離
        public const int DataVersion = 1;
    }
}
