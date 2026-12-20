namespace SecondBot.Client {
    static class Constants
    {
        public const string COMMANDS = "マニュアル(manual),ギャル文字変換 変換したい文言,ギャル文字 ON/OFF,座って uuid,休憩,立って,おいで,止まれ,前へ,後ろへ,右へ,左へ,テレポ sim/x/y/z,うろうろ,終了,グループ groupname,帰って/戻って,チャットモード 指名or全レス,どこ,タッチ uuid,ランダム発言 ON/OFF,アニメリスト,アニメ アニメ名,踊って,○○に伝えて：本文,○○によろしく言っといて,みんなに教えておいて：本文,共有メモを消して,○○をブラックリストに入れて/外して,ブラックリスト見せて,巡回止めて/巡回再開(オーナーのみ)";

        public const double RANDOM_CHAT_TIMER = 180;
        // ランダム発言は、周りの公開チャットがこの秒数途切れて
        // 静かになってからにする (会話の途中に割り込まない)。
        public const double RANDOM_CHAT_QUIET_SECONDS = 180;
        public const string RANDOM_CHAT_SEED_MESSAGE = "ランダム";
        public const double LOITER_TIMER = 10;
        public const int LOITER_RADIUS = 10;

        public const string SETTING_XML_FILENAME = ".settings.xml";

        public const string NOTECARD_TEXT_FILENAME = "notecard.txt";
        public const int NOTECARD_CREATE_TIMEOUT = 1000 * 10;

        public const string LOGDIR = "log";
        public const string CHATLOGFILE = "chat.txt";
        public const string LOGFILE = "log.txt";

        public const string OPENAIIMAGEDIR = "openai_images";
    }
}
