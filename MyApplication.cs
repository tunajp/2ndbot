using System.Runtime.Loader;
using System.Reflection;
using System.Text;

using NMeCab.Specialized;
using System.Linq;

using LibreMetaverse;
using LibreMetaverse.Packets;

namespace SecondBot.Client {
    enum ChatMode {
        Nominate = 0,
        All,
    }
    public enum ChatApi {
        chatgpt = 0,
        gemini,
    }
    public class MyApplication {
        MyClient mclient;
        private BotData botData;
        private Lang lang;
        private string firstname;
        private string firstPerson = "ボク";
        LoginParams ClientLogin;

        List<UUID> currentAnims;
        private System.Timers.Timer updateTimer;
        // 追従対象は表示名ではなくUUIDで保持する (issue #163 第2段階)。
        // 同名・酷似名の別人へ乗り換えないため。UUID.Zero は追従なし。
        private UUID followTargetId = UUID.Zero;

        private bool randomChat;

        private bool loiter;
        // 明示的に「うろうろして」と頼まれたloiterかどうか。
        // 自律行動のloiterと違い、会話中ガードで止めない
        // (頼んだ発言そのものが会話中判定を作るため)。
        private bool explicitLoiter;
        // 姿勢保持: 座る依頼に応じた後は、うろうろ・自律行動で
        // 立ち上がらせて姿勢を崩さない。立つ/止まる/うろうろ/
        // 追従/テレポで解除し、放置固定にならないよう30分で切れる。
        private DateTime postureHeldUntil = DateTime.MinValue;
        private string postureHoldReason = "";
        private DateTime lastLoiterSkipLog = DateTime.MinValue;
        private Patrol patrol;
        private RuntimeStateStore runtimeState;
        private string manualGroupId = "";
        private DateTime lastRuntimeStateCheck = DateTime.MinValue;
        private string lastRuntimeStateSignature = "";
        private BuildObject buildObject;
        private MemoryWatch memoryWatch;
        private DiskWatch diskWatch;
        private ConnectionStats connectionStats;
        private bool dancing;
        private DateTime lastLoiterDateTime;
        private Vector3 loiterStartRegionPos;
        // うろうろ引っかかり検知: 前回の移動目標と移動開始位置
        private Vector3? loiterTargetPos = null;
        private Vector3 loiterMoveStartPos;
        // 段階1 (issue #208): 引っかかった方向をそのうろうろの間だけ避ける。
        private readonly LoiterAvoidance loiterAvoidance = new LoiterAvoidance();
        private int loiterStuckAttempt;
        private bool loiterNearTarget;
        // 段階2 (issue #208): 歩ける場所の地図のshadow記録と集計出力。
        private WalkMapConfigStore walkMapConfig;
        private WalkMapRecorder walkMapRecorder;
        // 段階3 (issue #208): mode=on の道選びで渡す中継点の残り。
        // 先頭が現在の移動目標 (loiterTargetPos) で、到達したら
        // 1秒タイマーで次を渡す。引っかかり・座位・追従・巡回等で
        // うろうろが止まったら捨てる。
        private readonly Queue<Vector3> walkRouteWaypoints = new Queue<Vector3>();
        private DateTime walkRouteWaypointSince = DateTime.MinValue;
        // 日別指標用: 経路が進行中か (最終中継点の発行後も
        // 完了/打ち切りが決まるまで true)。再起動を跨いだ経路は
        // 完了にも打ち切りにも入らない。
        private bool walkRouteActive;
        // 日別指標用: loiter move で選んだ最終目標。到達
        // (水平2m以内)・引っかかり・中断・次の目標選択で閉じる。
        private Vector3? loiterGoalPos = null;
        public DateTime lastChatDateTime;
        // 相手から話しかけられた最後の時刻 (自分のランダム発言では更新しない)。巡回・うろうろの会話中判定用。
        public DateTime lastIncomingChatDateTime = DateTime.MinValue;
        // 周りの人の公開チャットを最後に聞いた時刻。自分宛てで
        // なくても更新し、ランダム発言の「静かなときだけ」判定に使う。
        private DateTime lastPublicChatDateTime = DateTime.MinValue;
        // ランダム発言を見送った理由のログを出す最短間隔の管理用。
        private DateTime lastRandomSkipLog = DateTime.MinValue;
        private List<Primitive>? MovementTargetPrims;
        // 自律行動: 次に行動を選び直す時刻と今の行動
        private DateTime nextBehaviorAt = DateTime.MinValue;
        private string currentBehavior = "";
        // はまり検知: うろうろ中なのに位置が変わらない状態の開始時刻と場所
        private Vector3 stuckWatchPos;
        private DateTime stuckWatchSince = DateTime.MinValue;
        private DateTime lastStuckReturn = DateTime.MinValue;
        private readonly Random behaviorRandom = new Random();
        // チャットモード自動切替: 手動切替の尊重期限と直近チャット履歴
        private DateTime chatModeManualUntil = DateTime.MinValue;
        // おとなしくモード: イベント等で混雑しているときはランダム発言と
        // 自律ダンス・うろうろを止める (指名モードと同じ判定で入る)。
        private bool quietMode = false;
        // イベント混雑検知 (EventSitOnCrowd の場所だけ): 人が増えたら
        // イベント開始と判断し、うろうろを止めて端で座り、
        // ランダム発言も止める。人数の数字だけを見る。
        // 汎用化 (2027-01-01): 全体設定 event-crowd.json の mode
        // (off/shadow/on) と感度プリセットで運用者が調整する。
        // shadow は判断とログだけで行動はしない (データ取り用)。
        // 検知してもオーナーへIM通知はしない (2027-01-01 つな判断)。
        private EventCrowdConfigStore eventCrowdConfig;
        // プロフィール管理 (profile.json)。ファイルがなければ何も
        // しない。適用は「現行取得→指定項目だけ差し替え→送信→
        // 再取得で確認」の順で、状態機械は CheckProfile が回す。
        private ProfileConfigStore profileConfig;
        private string profileAppliedHash = "";
        private int profileStage = 0; // 0=待機 1=取得中 2=確認の再取得中
        private DateTime profileStageSince = DateTime.MinValue;
        private DateTime profileNextAttempt = DateTime.MinValue;
        private ProfileConfig? profilePending;
        private string profilePendingHash = "";
        private Avatar.AvatarProperties? profileFetched;
        private Avatar.Interests? profileFetchedInterests;
        private Avatar.AvatarProperties? profileDesired;
        private Avatar.Interests? profileDesiredInterests;
        private EventCrowdWatch eventCrowd = new EventCrowdWatch();
        private bool eventCrowdActive = false;
        // はっちゃけモード (EventJoinOnCrowd の場所): イベントと
        // 判断したら集まりへ寄り、既存のダンス・ジェスチャーで
        // 盛り上がる。eventCrowdActive (静かにする側) とは排他。
        private bool eventJoinActive = false;
        private bool eventCrowdShadowActive = false;
        private string eventCrowdConflictWarnedPlace = "";
        private string eventCrowdPlaceName = "";
        private DateTime lastEventCrowdSample = DateTime.MinValue;
        private DateTime lastEventCrowdSummary = DateTime.MinValue;
        private readonly List<DateTime> recentChatTimes = new List<DateTime>();
        private readonly Dictionary<UUID, DateTime> recentSpeakers = new Dictionary<UUID, DateTime>();
        // 直近の公開チャット (宛先判定の材料)。名前:本文 を最大8件。
        private readonly List<string> recentChatLines = new List<string>();

        string? activeGroup;
        // 「立川君終了」による意図的なログアウトかどうか
        private bool intentionalExit = false;
        // ログイン再試行 (issue #149) の状態。連続失敗回数と最初の失敗時刻、
        // 待機中タスクのキャンセル用。countedOut はBOT数カウンタを
        // 二重に減らさないための印 (失敗と切断が両方来ても1回だけ)。
        private int loginFailureCount = 0;
        private DateTime firstLoginFailureUtc = DateTime.MinValue;
        private CancellationTokenSource? loginRetryCts;
        private bool loginRetryPending = false;
        private bool countedOut = false;
        // SL環境情報 (EEP) 診断 (issue #153)。同じリージョンで取得を
        // 繰り返さないための印と、イベント受信回数。
        private string lastEnvironmentRegion = "";
        private int environmentEventCount = 0;
        // 周囲プリム実データ診断 (issue #163 第0段階)。同じリージョンで
        // 繰り返さないための印 (別のリージョンへ行って戻れば再調査する)。
        private string lastPrimSurveyRegion = "";
        // 座る候補のオブジェクト名キャッシュ (issue #163 第1段階)。
        // 名前は変わりうるので短いTTLで、件数にも上限を置く。
        private readonly Dictionary<UUID, (string Name, DateTime At)> sitNameCache = new();
        private readonly object sitNameCacheGate = new();
        // SLの空の一言 (issue #155) に使う最新の環境情報。
        // リージョンが変わったら古い空を使わないよう捨てる。
        private volatile SkyRemark.SkySnapshot? skySnapshot;
        // SLフレンドリスト準備完了 (issue #159)。迎え挨拶の判定と、
        // 未準備の間に既存の迎え待ちを取り消さないために使う。
        private volatile bool friendsListReady = false;

        List<string> nicknames;
        string? home;
        string? bed;
        string? openai_apikey;
        string? gemini_apikey;
        string? gemini_model;
        string? openai_model;
        string? script;
        string? activeGroupName;
        string owner;
        UUID? ownerUuid;

        // SLのユーザー名は大文字小文字を区別せず、違いだけの別アカウントは
        // 作れない。設定に小文字で書かれていてもオーナー判定が落ちないよう
        // 区別なしで比較する。
        internal static bool IsOwnerName(string? fromName, string? owner) {
            return !string.IsNullOrEmpty(fromName) && !string.IsNullOrEmpty(owner)
                && string.Equals(fromName.Trim(), owner.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        bool IsOwner(UUID fromUUID, string fromName) =>
            OwnerIdentity.Matches(fromUUID, fromName, this.owner, this.ownerUuid, diagnostic: true);

        private readonly SecurityDenyReplyLimiter denyReplyLimiter = new();
        // 拒否返信の抑制ログも連打しない (issue #216)。
        private readonly SuppressionLogGate denyLogGate = new();

        // 自動受諾の可否判定 (security.json)。拒否時は判定基準を
        // 明かさない一言だけIMで返す (無言拒否は不親切なため)。
        // 同じ相手への返信は10分に1回まで (連投対策)。
        bool CheckSecurity(SecurityAction action, UUID fromUUID, string fromName,
                string? message = null) {
            var tier = IsOwner(fromUUID, fromName) ? SecurityTier.Owner
                : this.sharedFriends.IsFriend(fromUUID) ? SecurityTier.Friend
                : SecurityTier.Other;
            bool allowed = this.security.Current.IsAllowed(tier, action);
            Console.WriteLine("security: action=" + action + " tier=" + tier
                + " allowed=" + allowed + " from=" + fromName);
            if (!allowed) this.ReplySecurityDeny(action, fromUUID, fromName, message);
            return allowed;
        }

        void ReplySecurityDeny(SecurityAction action, UUID fromUUID,
                string fromName, string? message) {
            if (!this.security.Current.ReplyOnDenyEnabled) return;
            if (!this.denyReplyLimiter.TryAcquire(fromUUID.ToString(), DateTime.UtcNow)) {
                // 要約は相手別に出す (issue #216)。相手は平文ではなく
                // runtime-state と同じ salt 付きハッシュで出す。
                string partnerHash =
                    this.runtimeState.HashKey(fromUUID.ToString());
                if (this.denyLogGate.ShouldLog(
                        "deny:" + action, partnerHash,
                        DateTime.UtcNow, out int suppressed)) {
                    Console.WriteLine("security: deny reply suppressed (rate limit)"
                        + " action=" + action
                        + " partner=" + partnerHash
                        + (suppressed > 0 ? " suppressed=" + suppressed : ""));
                }
                return;
            }
            string key = action switch {
                SecurityAction.TeleportRequest => "reply.deny_teleport",
                SecurityAction.FriendRequest => "reply.deny_friend",
                SecurityAction.InventoryOffer => "reply.deny_inventory",
                SecurityAction.GroupInvitation => "reply.deny_group",
                _ => "reply.deny_inventory",
            };
            // 要求に添えられた文面で相手の言語が分かればその言語、
            // 分からなければBOTの言語で返す。
            string language = DetectMessageLanguage(message) ?? this.lang.Language;
            try {
                this.mclient.Say(fromUUID, this.lang.GetFor(language, key), 0, 1);
                Console.WriteLine("security: deny reply sent action=" + action
                    + " lang=" + language + " from=" + fromName);
            } catch (Exception ex) {
                Console.WriteLine("security: deny reply failed: " + ex.Message);
            }
        }

        // 文面から言語を推定する。日本語文字があれば ja、英字があれば en、
        // 空・記号のみ等で判別できなければ null。
        internal static string? DetectMessageLanguage(string? message) {
            if (string.IsNullOrEmpty(message)) return null;
            bool hasLatin = false;
            foreach (char c in message) {
                if ((c >= '぀' && c <= 'ゟ') || (c >= '゠' && c <= 'ヿ')
                        || (c >= '一' && c <= '鿿') || (c >= 'ｦ' && c <= 'ﾝ')) {
                    return "ja";
                }
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')) hasLatin = true;
            }
            return hasLatin ? "en" : null;
        }

        MeCabIpaDicTagger tagger;

        private Dictionary<string, List<string>> commandDic = new Dictionary<string, List<string>>();
        private int commandDicLangVersion = -1;
        private Dictionary<string, List<string>> danceDic = new Dictionary<string, List<string>>();

        ChatMode chatMode; // 0:指名モード 1:全レス
        ChatApi chatApi; // chatgpt / gemini
        private ManualResetEvent GroupsEvent = new ManualResetEvent(false);

        private ManualResetEvent ItemEvent = new ManualResetEvent(false);

        Dictionary<UUID, Primitive> PrimsWaiting = new Dictionary<UUID, Primitive>();
        AutoResetEvent AllPropertiesReceived = new AutoResetEvent(false);

        private Logger logger;

        private IdleTalkCommand idletalkcommand;
        private _2ndbot.Commands.VoiceProbe? voiceProbe;
        private readonly _2ndbot.Commands.VoiceReply voiceReply = new _2ndbot.Commands.VoiceReply();
        private StandupCommand standupcommand;
        private TeleportCommand teleportcommand;
        private MoveCommand movecommand;
        private AnimationCommand animationcommand;
        private CreateNotecardCommand createnotecardcommand;
        private InventoryListCommand inventorylistcommand;

        private Gestures gestures;
        private GreetConfigStore greetConfig;
        private GreetHistory greetHistory;
        private readonly ProactiveGreetTracker greetTracker = new ProactiveGreetTracker();
        private DateTime lastGreetCheckAt = DateTime.MinValue;
        private SecuritySettingsStore security;
        private SharedMemoryStore sharedFriends;
        private readonly PraiseReaction praiseReaction = new PraiseReaction();

        public MyApplication(string firstname, string lastname, string pass, string start, List<string> nicknames, string? home,string? bed, string? openai_apikey, string? gemini_apikey, string? gemini_model, string? openai_model, string? script, string? active_group, string owner, string? data_dir = null, string? first_person = null, string? language = null, string intentMode = "tag", UUID? ownerUuid = null) {

            AssemblyLoadContext.Default.Unloading += MethodInvokedOnSigTerm;

            this.firstname = firstname;
            if (!string.IsNullOrWhiteSpace(first_person)) this.firstPerson = first_person;
            this.botData = new BotData(firstname, lastname, data_dir);
            this.lang = Lang.Load(language, this.botData.DirectoryPath);
            this.runtimeState = new RuntimeStateStore(
                this.botData.MemoryDirectory);
            this.patrol = new Patrol(this.botData.PatrolPath,
                this.runtimeState);
            this.security = new SecuritySettingsStore(this.botData.SecurityPath);
            this.sharedFriends = new SharedMemoryStore(this.botData.DirectoryPath);
            this.gestures = new Gestures(this.botData.GesturesPath);
            this.greetConfig = new GreetConfigStore(this.botData.GreetPath);
            this.eventCrowdConfig = new EventCrowdConfigStore(this.botData.EventCrowdPath);
            this.profileConfig = new ProfileConfigStore(this.botData.ProfilePath);
            this.greetHistory = new GreetHistory(
                System.IO.Path.Combine(this.botData.MemoryDirectory, "greet-history.json"));
            this.walkMapConfig = new WalkMapConfigStore(this.botData.WalkmapPath);
            this.walkMapRecorder = new WalkMapRecorder(
                this.botData.MemoryDirectory, this.botData.LogDirectory);
            this.memoryWatch = new MemoryWatch(
                System.IO.Path.Combine(this.botData.LogDirectory, "memory.json"),
                () => { using var pr = System.Diagnostics.Process.GetCurrentProcess(); return pr.WorkingSet64; },
                () => GC.GetTotalMemory(false));
            this.diskWatch = new DiskWatch(
                System.IO.Path.Combine(this.botData.LogDirectory, "disk.json"),
                this.botData.DirectoryPath, null);
            this.connectionStats = new ConnectionStats(
                System.IO.Path.Combine(this.botData.LogDirectory, "stats.json"));
            this.logger = new Logger(firstname + "_" + lastname, this.botData.LogDirectory);

            this.chatMode = ChatMode.All; // 既定は全レスモード (指名モードへは「立川君チャットモード指名」で切替)
            // 頼まれた状態は再起動で初期値に戻さない (issue #213)。
            {
                var saved = this.runtimeState.Snapshot();
                var nowUtc = DateTime.UtcNow;
                if (saved.RandomChat is bool randomChatSaved)
                    this.randomChat = randomChatSaved;
                else this.randomChat = true;
                if (saved.ChatModeManual.Length > 0
                        && RuntimeStateStore.ParseUtc(
                            saved.ChatModeManualUntilUtc, nowUtc, true)
                            is DateTime manualUntil
                        && manualUntil > nowUtc) {
                    this.chatMode = saved.ChatModeManual == "nominate"
                        ? ChatMode.Nominate : ChatMode.All;
                    this.chatModeManualUntil = manualUntil;
                }
                if (saved.FollowTargetId.Length > 0
                        && UUID.TryParse(saved.FollowTargetId, out var followId))
                    this.followTargetId = followId;
                this.explicitLoiter = saved.ExplicitLoiter;
                this.loiter = saved.ExplicitLoiter;
                this.manualGroupId = saved.ManualGroupId;
                if (RuntimeStateStore.ParseUtc(
                        saved.FirstLoginFailureUtc, nowUtc) is DateTime firstFail) {
                    this.firstLoginFailureUtc = firstFail;
                    this.loginFailureCount = saved.LoginFailureCount;
                }
                if (RuntimeStateStore.ParseUtc(
                        saved.LastRandomSpeechUtc, nowUtc) is DateTime lastRandom)
                    this.lastChatDateTime = lastRandom.ToLocalTime();
            }
            // gemini_apikeyが設定されていたら最初からGeminiで会話する
            this.chatApi = (gemini_apikey != null && gemini_apikey.Length > 0) ? ChatApi.gemini : ChatApi.chatgpt;
            this.currentAnims = new List<UUID>();
            this.dancing = false;
            this.lastLoiterDateTime = DateTime.Now;
            if (this.lastChatDateTime == DateTime.MinValue)
                this.lastChatDateTime = DateTime.Now;

            // firstname とフルネームは設定に無くても常に呼び名として扱う
            // (BotConfig.NicknameList でも補完されるが、ここでも保証する)。
            this.nicknames = BotConfig.BuildNicknameList(firstname, lastname, nicknames);
            this.home = home;
            this.bed = bed;
            this.openai_apikey = openai_apikey;
            this.gemini_apikey = gemini_apikey;
            this.gemini_model = gemini_model;
            this.openai_model = openai_model;
            this.script = script;
            this.activeGroupName = active_group;
            this.owner = owner;
            this.ownerUuid = ownerUuid;

            this.tagger = MeCabIpaDicTagger.Create();

            this.BuildCommandDic();

            this.danceDic = this.botData.LoadDances();

            this.mclient = new MyClient();
            this.mclient.galMojiMode =
                this.runtimeState.Snapshot().GalMoji;
            // LLSDログインは新ライブラリで既定 (USE_LLSD_LOGIN廃止)
            this.mclient.Settings.AssetCache.Enabled = true;
            // 周囲のプリム一覧を使うため (ゴミ片付け・椅子探し等)
            this.mclient.Settings.World.TrackObjects = true;

            this.mclient.Network.LoginProgress += Network_OnLogin;
            this.mclient.Avatars.AvatarPropertiesReply += OnOwnProfilePropertiesReply;
            this.mclient.Avatars.AvatarInterestsReply += OnOwnProfileInterestsReply;
            this.mclient.Network.SimConnected += Network_OnSimConnected;
            this.mclient.Network.Disconnected += Network_OnDisconnected;

            this.mclient.Self.ChatFromSimulator += Self_ChatFromSimulator;
            this.mclient.Self.IM += Self_IM;
            this.mclient.Self.AnimationsChanged += Self_AnimationsChanged;
            this.mclient.Self.ScriptDialog += Self_ScriptDialog;

            this.mclient.Inventory.InventoryObjectOffered += Inventory_InventoryObjectOfferd;
            this.mclient.Inventory.FolderUpdated += Inventory_OnFolderUpdated;
            this.mclient.Friends.FriendshipOffered += Frind_FrienshipOfferd;
            // SLフレンドリストは迎え挨拶の判定だけに使う (issue #159)。
            // 準備完了の確認用に件数だけ残し、名前・IDは出さない。
            this.mclient.Friends.friendsListReady += (sender, e) => {
                this.friendsListReady = true;
                Console.WriteLine("friends: list ready count=" + e.Count);
            };
            this.mclient.Objects.ObjectProperties += Objects_OnObjectProperties;
            this.mclient.Groups.GroupInvitation += Group_GroupInvitation;

            // https://github.com/cinderblocks/libremetaverse/blob/master/LibreMetaverse.GUI/AvatarList.cs
            this.mclient.Grid.CoarseLocationUpdate += Grid_CoarseLocationUpdate;
            this.mclient.Network.SimChanged += Network_OnCurrentSimChanged;
            // SL環境情報 (EEP) 診断 (issue #153)。サーバーから環境が
            // 送られてくるか、リージョン／パーセル／レガシーの別に残す。
            this.mclient.Environment.RegionEnvironmentUpdated += (sender, e) => {
                this.environmentEventCount += 1;
                string regionName = this.mclient.Network.CurrentSim?.Name ?? "";
                Console.WriteLine(EnvironmentDiagnostics.Summarize("region-event",
                    regionName, e.Environment)
                    + " events=" + this.environmentEventCount);
                this.UpdateSkySnapshot("region-event", regionName, e.Environment);
            };
            this.mclient.Environment.ParcelEnvironmentUpdated += (sender, e) => {
                this.environmentEventCount += 1;
                string regionName = this.mclient.Network.CurrentSim?.Name ?? "";
                Console.WriteLine(EnvironmentDiagnostics.Summarize("parcel-event",
                    regionName, e.Environment)
                    + " events=" + this.environmentEventCount);
                this.UpdateSkySnapshot("parcel-event", regionName, e.Environment);
            };
            this.mclient.Environment.LegacyEnvironmentUpdated += (sender, e) => {
                this.environmentEventCount += 1;
                Console.WriteLine(EnvironmentDiagnostics.SummarizeLegacy(
                    this.mclient.Network.CurrentSim?.Name ?? "", e.Environment?.Settings)
                    + " events=" + this.environmentEventCount);
            };
            this.mclient.Objects.AvatarUpdate += Objects_OnNewAvatar;
            this.mclient.Objects.TerseObjectUpdate += Objects_OnObjectUpdated;

            string firstName = firstname;
            string lastName = lastname;
            string password = pass;

            this.ClientLogin = mclient.Network.DefaultLoginParams(firstName, lastName, password, "2ndbot", "1.0");
            this.ClientLogin.Start = start;

            this.mclient.Network.BeginLogin(this.ClientLogin);

            updateTimer = new System.Timers.Timer(1000);
            updateTimer.Elapsed += new System.Timers.ElapsedEventHandler(updateTimer_Elapsed);
            updateTimer.Start();

            this.idletalkcommand = new IdleTalkCommand(this.mclient, this.botData, this.nicknames.Count > 0 ? this.nicknames[0] : firstname, this.firstPerson, this.lang,
                runtimeState: this.runtimeState);
            this.idletalkcommand.OwnerName = this.owner;
            this.idletalkcommand.OwnerUuid = this.ownerUuid;
            this.idletalkcommand.IntentBotNames = this.nicknames;
            this.idletalkcommand.IntentMode = intentMode;
            this.idletalkcommand.OnIntentDenied = this.ReplyCommandDenied;
            this.idletalkcommand.PrepareL2 = this.PrepareConversationalL2;
            this.idletalkcommand.ExecuteL2 = this.ExecuteConversationalL2;
            this.idletalkcommand.SitCandidates = this.GetSitCandidatesAsync;
            this.idletalkcommand.NamedParameterCandidates = this.MatchNamedParameter;
            this.idletalkcommand.SkySnapshotProvider = () => this.skySnapshot;
            this.idletalkcommand.FriendsListReadyProvider = () => this.friendsListReady;
            this.idletalkcommand.OnNaturalAction = (action, fromUUID, fromName, message, type) => {
                switch (action) {
                    case "dance_solo": this.danceCommand(fromUUID, fromName, "", type); break;
                    case "sit_pad": this.sitDancePad(fromUUID: fromUUID, type: type); break;
                    case "sit_chair": this.sitChair(fromUUID: fromUUID, type: type); break;
                    case "stand": this.standCommand(fromUUID, fromName, "", type); break;
                    case "loiter": this.loiterCommand(fromUUID, fromName, "", type); break;
                    case "stop": this.stopCommand(fromUUID, fromName, "", type); break;
                    case "rest": this.restCommand(fromUUID, fromName, "", type); break;
                    case "gal_on": this.galmojiCommand(fromUUID, fromName, "ギャル文字 on", type); break;
                    case "gal_off": this.galmojiCommand(fromUUID, fromName, "ギャル文字 off", type); break;
                    case "help": this.helpCommand(fromUUID, fromName, message, type); break;
                    case "manual": this.manualCommand(fromUUID, fromName, message, type); break;
                    case "version": this.versionCommand(fromUUID, fromName, message, type); break;
                    case "link": this.linkCommand(fromUUID, fromName, message, type); break;
                    case "where": this.whereCommand(fromUUID, fromName, message, type); break;
                    default: throw new InvalidOperationException("Unknown conversational intent.");
                }
            };
            this.standupcommand = new StandupCommand(this.mclient);
            this.teleportcommand = new TeleportCommand(this.mclient, this.lang);
            this.movecommand = new MoveCommand(this.mclient);
            this.animationcommand = new AnimationCommand(this.mclient);
            this.createnotecardcommand = new CreateNotecardCommand(this.mclient, this.botData, this.nicknames.Count > 0 ? this.nicknames[0] : this.firstname, this.lang);
            this.inventorylistcommand = new InventoryListCommand(this.mclient);

        }

        // 頼まれた状態を runtime-state へ保存する (issue #213)。
        // 変化があったときだけ書くよう、署名で間引く。
        private void PersistRuntimeState(bool force = false) {
            string signature = string.Join("|",
                this.randomChat, this.mclient?.galMojiMode ?? false,
                this.chatMode, this.chatModeManualUntil.Ticks,
                this.followTargetId, this.explicitLoiter,
                this.manualGroupId, this.loginFailureCount,
                this.firstLoginFailureUtc.Ticks,
                this.lastChatDateTime.Ticks / TimeSpan.TicksPerMinute);
            if (!force && signature == this.lastRuntimeStateSignature) return;
            this.lastRuntimeStateSignature = signature;
            this.runtimeState.Update(d => {
                d.RandomChat = this.randomChat;
                d.GalMoji = this.mclient?.galMojiMode ?? false;
                bool manualActive =
                    DateTime.UtcNow < this.chatModeManualUntil;
                d.ChatModeManual = manualActive
                    ? (this.chatMode == ChatMode.Nominate
                        ? "nominate" : "all") : "";
                d.ChatModeManualUntilUtc = manualActive
                    ? RuntimeStateStore.FormatUtc(this.chatModeManualUntil)
                    : "";
                d.FollowTargetId = this.followTargetId == UUID.Zero
                    ? "" : this.followTargetId.ToString();
                d.FollowUntilUtc = this.followTargetId == UUID.Zero
                    ? "" : RuntimeStateStore.FormatUtc(
                        DateTime.UtcNow.AddHours(12));
                d.ExplicitLoiter = this.explicitLoiter;
                d.ManualGroupId = this.manualGroupId;
                d.FirstLoginFailureUtc =
                    this.firstLoginFailureUtc == DateTime.MinValue
                        ? "" : RuntimeStateStore.FormatUtc(
                            this.firstLoginFailureUtc);
                d.LoginFailureCount = this.loginFailureCount;
                d.LastRandomSpeechUtc = RuntimeStateStore.FormatUtc(
                    this.lastChatDateTime.ToUniversalTime());
            });
        }

        public void exitApp() {
            // 終了時に地図の未保存分を書き出す (最大3分分の消失防止)。
            try {
                this.walkMapRecorder?.Flush(DateTime.UtcNow,
                    this.walkMapConfig?.Current
                        ?? new WalkMapConfig(),
                    null, Array.Empty<WalkMapRolePlace>());
            } catch (Exception ex) {
                Console.WriteLine("walkmap: flush on exit failed reason="
                    + ex.GetType().Name);
            }
            this.PersistRuntimeState(force: true);
            this.intentionalExit = true;
            // ログイン再試行の待機中なら、止めたはずのBOTが復活しないよう止める。
            this.loginRetryCts?.Cancel();
            this.voiceProbe?.Dispose();
            this.loiter = false;
            this.explicitLoiter = false;
            this.stopDance();
            this.updateTimer?.Stop();
            this.mclient.Network.Logout();
        }

        // 設定ファイルの変更でこのBOTだけ止める場合。プロセス全体は
        // 終了させず、再追加・再起動を待てるようにする。
        public bool ManagedStop { get; private set; } = false;
        public void StopForSettingsChange() {
            this.ManagedStop = true;
            this.exitApp();
        }

        void MethodInvokedOnSigTerm(AssemblyLoadContext sender) {
            Console.WriteLine("SIGHUP");
        }

        // ログイン失敗の記録（無限ループ防止用）。アプリのフォルダに
        // 失敗時刻（UTC ticks）を1行ずつ残し、30分以内の回数を数える。
        string LoginFailureFile =>
            System.IO.Path.Combine(this.botData.DirectoryPath, "login-failures.txt");

        int RecordLoginFailure(int memoryCount) {
            var now = DateTime.UtcNow;
            var times = new List<DateTime>();
            try {
                if (System.IO.File.Exists(LoginFailureFile)) {
                    foreach (var line in System.IO.File.ReadAllLines(LoginFailureFile)) {
                        if (long.TryParse(line.Trim(), out long ticks)
                                && ticks >= DateTime.MinValue.Ticks
                                && ticks <= DateTime.MaxValue.Ticks) {
                            var t = new DateTime(ticks, DateTimeKind.Utc);
                            if (t <= now && now - t < TimeSpan.FromMinutes(30))
                                times.Add(t);
                        }
                    }
                }
                times.Add(now);
                string tmp = LoginFailureFile + ".tmp";
                System.IO.File.WriteAllLines(tmp,
                    times.Select(t => t.Ticks.ToString()));
                System.IO.File.Move(tmp, LoginFailureFile, true);
                return LoginRetry.EffectiveFailureCount(memoryCount, times.Count);
            } catch (Exception ex) {
                Console.WriteLine("failed to record login failure: " + ex.GetType().Name);
                // 書けなくても読めた分とメモリ内カウントで判定する。
                return LoginRetry.EffectiveFailureCount(
                    memoryCount, times.Count + 1);
            }
        }

        void ClearLoginFailures() {
            try {
                if (System.IO.File.Exists(LoginFailureFile)) {
                    System.IO.File.Delete(LoginFailureFile);
                }
            } catch (Exception ex) {
                Console.WriteLine("failed to clear login failures: " + ex.GetType().Name);
            }
        }
        // BOT数カウンタを1回だけ減らす。減らした結果0になったら true。
        bool CountOut() {
            if (this.countedOut) return false;
            this.countedOut = true;
            Program.myAppCount -= 1;
            return Program.myAppCount == 0;
        }

        // ログイン失敗時の再試行 (issue #149)。プロセス終了とsystemdの
        // 再起動に頼らず、このBOTだけ間隔を空けて再ログインを試みる。
        // 打ち切りの判定は LoginRetry (分類と上限) に任せる。
        void HandleLoginFailure(string? message) {
            Console.WriteLine("Login Failed: " + message);
            if (this.ManagedStop || this.intentionalExit) return;
            var now = DateTime.UtcNow;
            if (this.loginFailureCount == 0) this.firstLoginFailureUtc = now;
            this.loginFailureCount += 1;
            this.PersistRuntimeState(force: true);
            int failures30Min = RecordLoginFailure(this.loginFailureCount);
            // ファイル側件数も再試行判定に使う (再起動を挟んだ連続失敗対策)。
            int effectiveFailures = LoginRetry.EffectiveFailureCount(
                this.loginFailureCount, failures30Min);
            var kind = LoginRetry.Classify(message);
            TimeSpan? delay = LoginRetry.NextDelay(
                kind, effectiveFailures, now - this.firstLoginFailureUtc);
            if (delay == null) {
                Console.WriteLine(
                    $"login retry: giving up after {this.loginFailureCount} failures"
                    + $" kind={kind} failuresInLast30Min={failures30Min} reason={message}");
                lock (this.tagger) this.tagger.Dispose();
                if (CountOut()) {
                    // 再試行を打ち切ったので、再起動ループにならないよう
                    // 正常終了して止める (朝夜の定期報告で気づける)。
                    Environment.Exit(0);
                }
                return;
            }
            Console.WriteLine(
                $"login retry: attempt={this.loginFailureCount} kind={kind}"
                + $" nextInSeconds={(int)delay.Value.TotalSeconds}"
                + $" failuresInLast30Min={failures30Min} reason={message}");
            this.loginRetryCts?.Cancel();
            var cts = new CancellationTokenSource();
            this.loginRetryCts = cts;
            this.loginRetryPending = true;
            _ = Task.Run(async () => {
                try {
                    await Task.Delay(delay.Value, cts.Token);
                } catch (TaskCanceledException) {
                    return;
                }
                this.loginRetryPending = false;
                if (this.ManagedStop || this.intentionalExit) return;
                Console.WriteLine("login retry: trying again");
                this.friendsListReady = false;
                this.mclient.Network.BeginLogin(this.ClientLogin);
            });
        }

        async void Network_OnLogin(object? sender, LoginProgressEventArgs e) {
            // 失敗の処理はフィード取得より先にやる。取得が詰まると
            // 再試行まで止まってしまうため (2026-12-24の長時間不在対策)。
            if (e.Status == LoginStatus.Failed) {
                HandleLoginFailure(e.Message);
                return;
            }
            String mes = await SecondLifeFeedCommand.feed();
            if (e.Status == LoginStatus.Success) {
                Console.WriteLine("Login success");
                // プロフィール適用はログイン直後のバーストを避けて
                // 少し置いてから始める (CheckProfile が見る)。
                if (this.profileStage == 0)
                    this.profileNextAttempt = DateTime.UtcNow.AddSeconds(30);
                this.loginFailureCount = 0;
                this.firstLoginFailureUtc = DateTime.MinValue;
                this.PersistRuntimeState(force: true);
                this.loginRetryPending = false;
                this.loginRetryCts?.Cancel();
                this.voiceProbe?.Dispose();
                this.voiceProbe = new _2ndbot.Commands.VoiceProbe(this.mclient, this.gemini_apikey, this.gemini_model,
                    this.openai_apikey, this.openai_model, this.botData.DirectoryPath,
                    this.nicknames.Append(this.mclient.Self.Name),
                    (text, decision, token) => _ = this.HandleVoiceTranscriptAsync(text, decision, token));
                this.voiceProbe.Start();
                this.connectionStats.RecordLogin();
                ClearLoginFailures();
                // 起動直後はグループ表示が文字化けしたままになるので、
                // ログインしたら自動でアクティブグループを設定し直す。
                // .settings.xml の active_group で指定でき、未指定なら何もしない、
                // 空か none なら何もしない。
                string groupName = this.activeGroupName ?? "";
                if (this.manualGroupId.Length > 0
                        && UUID.TryParse(this.manualGroupId, out var manualGroup)) {
                    // 手動で変えたグループタグを再起動後も戻す。
                    Task.Run(() => {
                        for (int attempt = 0; attempt < 12; attempt++) {
                            try {
                                if (attempt > 0) Thread.Sleep(10000);
                                if (this.ActivateConversationalGroup(manualGroup))
                                    return;
                            } catch (Exception ex) {
                                Console.WriteLine(
                                    "failed to restore manual group: "
                                    + ex.GetType().Name);
                            }
                        }
                    });
                } else if (groupName.Length > 0 && groupName != "none") {
                    Task.Run(() => {
                        // ログイン直後はグループ一覧がまだ届いていないことがあるので、
                        // 見つかるまで少し待って何度か試す。
                        // グループに所属していない等で失敗してもBOTは止めない。
                        for (int attempt = 0; attempt < 12; attempt++) {
                            try {
                                if (attempt > 0) {
                                    Thread.Sleep(10000);
                                    this.mclient.ReloadGroupsCache();
                                }
                                if (this.ActivateGroupByName(groupName)) return;
                            } catch (Exception ex) {
                                Console.WriteLine("failed to activate group " + groupName + ": " + ex.Message);
                            }
                        }
                        Console.WriteLine("gave up activating group " + groupName);
                    });
                }
                this.loiterStartRegionPos = this.mclient.Self.SimPosition;
                this.mclient.Self.Chat(mes, 0, ChatType.Normal);
            }
        }
        void Network_OnSimConnected(object? sender, SimConnectedEventArgs e) {
            Console.WriteLine("Connected");
            this.ProbeEnvironment("sim-connected");
            this.ProbePrimSurvey("sim-connected");
            this.mclient.Self.RequestBalance();
            //this.mclient.Appearance.SetPreviousAppearance();
            //this.mclient.Groups.ActivateTitle()
        }
        void Network_OnDisconnected(object? sender, DisconnectedEventArgs e) {
            this.friendsListReady = false;
            this.voiceProbe?.Dispose();
            this.voiceProbe = null;
            Console.WriteLine("Disconnected");
            this.connectionStats.RecordDisconnect();
            // 設定変更による停止はProgram側で数えているので、
            // ここでは減らさずプロセスも終了させない。
            if (this.ManagedStop) {
                lock (this.tagger) this.tagger.Dispose();
                return;
            }
            // ログイン失敗の再試行待ち中に来た切断は、再試行側で
            // 数えているのでここでは減らさない (issue #149)。
            if (this.loginRetryPending) {
                Console.WriteLine("login retry: disconnected while waiting to retry, ignoring");
                return;
            }
            bool last = CountOut();
            lock (this.tagger) this.tagger.Dispose();
            Console.WriteLine("残り:" + Program.myAppCount);
            if (last) {
                // 意図しない切断は異常終了として、systemdの自動再起動に任せる。
                // 「立川君終了」のときだけ正常終了して再起動させない。
                Environment.Exit(this.intentionalExit ? 0 : 1);
            }
        }

        void Self_ChatFromSimulator(object? sender, ChatEventArgs e) {
            if (e.Message.Length > 0) this.logger.ChatLog(e.FromName + ":" + e.Message);
            //if (e.Message.Length > 0 && (this.mclient.MasterKey == e.SourceID || (this.mclient.MasterName == e.FromName && !this.mclient.AllowObjectMaster))) {
            //    this.mclient.Self.Chat(e.Message, 0, ChatType.Normal);
            //}
            Console.WriteLine("発言者:" + e.SourceID + " ," + this.nicknames[0] + ":" + this.mclient.Self.AgentID);
            if (e.Message.Length > 0 && e.SourceID != this.mclient.Self.AgentID) {
                if (e.SourceType != ChatSourceType.Agent) {
                    Console.WriteLine("Ignore this as it is not a chat from agent: " + e.FromName);
                    return;
                }
                if (e.FromName.Contains("LPB")) {
                    Console.WriteLine("Ignore this as it is LPB Dance System.");
                    return;
                }
                string message = e.Message;
                message = message.Trim();
                if (e.SourceType == ChatSourceType.Agent) {
                    this.lastPublicChatDateTime = DateTime.Now;
                    lock (this.recentChatTimes) {
                        this.recentChatTimes.Add(DateTime.UtcNow);
                        this.recentSpeakers[e.SourceID] = DateTime.UtcNow;
                        this.recentChatLines.Add(e.FromName + ": " + message);
                        if (this.recentChatLines.Count > 8) this.recentChatLines.RemoveAt(0);
                    }
                }

                Console.WriteLine(message);

                if (this.gestures.TryReact(this.mclient, message)) {
                    return;
                }

                bool found = this.IsAddressedToBot(message);
                if (found) {
                    // 名前を呼ばれて褒められたら、返事に加えて体でも喜ぶ。
                    this.TryPraiseReaction(message, addressed: true, channel: "public");
                    message = message.Replace("　", " ");
                    this.command(e.SourceID, e.FromName, message, 0);
                } else {
                    if (this.idletalkcommand.HandleIntentConfirmation(e.SourceID, e.FromName, message, 0,
                            onlyIfPending: true, out _)) return;
                    if (this.chatMode == ChatMode.All) {
                        Console.WriteLine(this.mclient.Self.AgentID + " " + e.SourceID);
                        try {
                            idletalkcommand.setKeys(this.chatApi, this.openai_apikey, this.gemini_apikey, this.gemini_model, this.openai_model);
                            // 全レスモードでも、自分宛てでない会話には黙っていい
                            lock (this.recentChatTimes) { idletalkcommand.RecentChatLines = new List<string>(this.recentChatLines); }
                            idletalkcommand.ExecuteUnaddressed(e.SourceID, e.FromName, message);
                        } catch(Exception ex) {
                            Console.WriteLine(ex.Message);
                        }
                    }
                }
            }
        }

        // 空白で区切られた単語・空白を含む呼び名 (フルネーム等) の一致判定。
        // 大文字小文字は区別せず、単語前後の句読点は取り除く
        // ("Tachikawa, hello" でも反応する)。
        internal static bool ContainsNickname(string message, IEnumerable<string> nicknames) {
            var names = nicknames
                .Select(n => n.Trim())
                .Where(n => n.Length > 0)
                .ToList();
            foreach (string name in names) {
                if (name.Contains(' ')
                        && message.Contains(name, StringComparison.OrdinalIgnoreCase)) {
                    return true;
                }
            }
            var single = new HashSet<string>(
                names.Where(n => !n.Contains(' ')), StringComparer.OrdinalIgnoreCase);
            if (single.Count == 0) return false;
            return message.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Any(word => single.Contains(word.Trim(
                    ',', '.', '!', '?', ':', ';', '(', ')', '[', ']', '"', '\'',
                    '、', '。', '！', '？', '「', '」')));
        }

        private bool IsAddressedToBot(string message, CancellationToken token = default) {
            token.ThrowIfCancellationRequested();
            if (ContainsNickname(message, this.nicknames)) return true;
            if (IdleTalkCommand.IsJapanese(message)) {
                lock (this.tagger) {
                    token.ThrowIfCancellationRequested();
                    return this.tagger.Parse(message).Any(n => this.nicknames.Contains(n.Surface.ToLower()));
                }
            }
            return false;
        }

        // 褒められたら体でも喜ぶ。gestures.json の PraiseGesture が
        // 設定されていればそのジェスチャーを優先し、未設定・再生失敗なら
        // 組み込みアニメーション JUMP_FOR_JOY (喜んで跳ぶ) にフォールバックする。
        // 座っている・踊っている・おとなしくモード中は邪魔をしない。
        // 発動経路は診断ログに残し、実地で確認できるようにする (UUIDは出さない)。
        private void TryPraiseReaction(string message, bool addressed, string channel) {
            try {
                bool blocked = this.dancing || this.quietMode
                    || this.mclient.Self.SittingOn != 0;
                string? word = this.praiseReaction.TryReact(
                    message, addressed, blocked, DateTime.Now);
                if (word == null) return;
                _ = Task.Run(async () => {
                    try {
                        if (await this.gestures.TryPlayPraiseAsync(this.mclient)) {
                            Console.WriteLine(
                                $"praise reaction: word={word} channel={channel} route=gesture");
                            return;
                        }
                        Console.WriteLine(
                            $"praise reaction: word={word} channel={channel} route=fallback-anim");
                        this.mclient.Self.AnimationStart(Animations.JUMP_FOR_JOY, true);
                        // 跳びっぱなしにならないよう、少し待って止める。
                        await Task.Delay(3000);
                        this.mclient.Self.AnimationStop(Animations.JUMP_FOR_JOY, true);
                    } catch (Exception ex) {
                        Console.WriteLine("praise reaction failed: " + ex.Message);
                    }
                });
            } catch (Exception ex) {
                Console.WriteLine("praise reaction failed: " + ex.Message);
            }
        }

        private async Task HandleVoiceTranscriptAsync(string text, _2ndbot.Commands.VoiceDecision? decision, CancellationToken token) {
            try {
                if (token.IsCancellationRequested) return;
                Console.WriteLine("voice: reply transcript received");
                this.lastPublicChatDateTime = DateTime.Now;
                bool addressed = this.IsAddressedToBot(text, token) ||
                    _2ndbot.Commands.VoiceAddressing.IsAddressed(text, this.nicknames, this.tagger, token) ||
                    decision?.Addressed == true;
                bool enabled = this.chatApi == ChatApi.gemini
                    ? !string.IsNullOrWhiteSpace(this.gemini_apikey)
                    : !string.IsNullOrWhiteSpace(this.openai_apikey);
                await this.voiceReply.HandleAsync(text, addressed, this.chatMode == ChatMode.All, enabled,
                    (message, maySkip, ct) => {
                        this.idletalkcommand.setKeys(this.chatApi, this.openai_apikey, this.gemini_apikey,
                            this.gemini_model, this.openai_model);
                        return this.idletalkcommand.ExecuteVoiceAsync(message, maySkip, ct);
                    }, token, decision?.ShouldReply);
            } catch (OperationCanceledException) when (token.IsCancellationRequested) {
            } catch (Exception ex) {
                Console.WriteLine("voice: reply setup failed: " + ex.GetType().Name);
            }
        }

        void Self_IM(object? sender, InstantMessageEventArgs e) {
            string message = e.IM.Message.Replace("　", " ");
            message = message.Trim();

            switch (e.IM.Dialog) {
                case InstantMessageDialog.RequestTeleport:
                    if (!CheckSecurity(SecurityAction.TeleportRequest,
                            e.IM.FromAgentID, e.IM.FromAgentName, message)) {
                        this.mclient.Self.TeleportLureRespond(
                            e.IM.FromAgentID, e.IM.IMSessionID, false);
                        break;
                    }
                    this.patrol.SuspendForManualMove();
                    this.loiter = false;
                    this.explicitLoiter = false;
                    this.stopDance();
                    Console.WriteLine("Accepting teleport lure:" + e.IM.FromAgentName);
                    standupcommand.setCurrentAnims(this.currentAnims);
                    standupcommand.Execute(e.IM.FromAgentID, e.IM.FromAgentName, message, 1);

                    this.mclient.Self.TeleportLureRespond(e.IM.FromAgentID, e.IM.IMSessionID, true);
                    break;
                case InstantMessageDialog.FriendshipOffered:
                    Console.WriteLine("FriendshipOffered");
                    //this.mclient.Friends.AcceptFriendship(e.IM.FromAgentID, e.IM.IMSessionID);
                    break;
                case InstantMessageDialog.MessageFromAgent:
                    Console.WriteLine(e.IM.FromAgentID + " " + e.IM.FromAgentName + " " + e.IM.Message);
                    if (e.IM.Message.Trim().Length > 0 && !e.IM.Message.Contains("typing")) {
                        this.logger.IMLog(e.IM.FromAgentName, e.IM.Message);
                        // IMは自分宛てなので、褒められたら体でも喜ぶ。
                        this.TryPraiseReaction(message, addressed: true, channel: "im");
                        this.command(e.IM.FromAgentID, e.IM.FromAgentName, message, 1);
                    }
                    break;
                case InstantMessageDialog.GroupInvitation:
                    Console.WriteLine("GroupInvitation:" + e.IM.FromAgentID + " " + e.IM.FromAgentName + " " + e.IM.Message);
                    break;
                default:
                    Console.WriteLine("ignored:" + e.IM.FromAgentID + " " + e.IM.FromAgentName + " " + e.IM.Message);
                    break;
            }
        }

        void command(UUID fromUUID, string fromName, string message ,int type) {
            // イベント誤検知の解除は確認待ちより先に受ける
            // (本人の明示フレーズだけが効き、確認の「はい」とは重ならない)。
            if (this.TryEventCrowdOverride(fromUUID, fromName, message, type)) return;
            if (this.idletalkcommand.HandleIntentConfirmation(fromUUID, fromName, message, type,
                    onlyIfPending: false, out long revision)) return;
            bool idleTalkExecute = false;
            bool commandFound = false;

            commandFound = commandSearch(fromUUID, fromName, message, type);

            if (!commandFound) {
                idleTalkExecute = true;
            }
            if(idleTalkExecute) {
                try {
                    idletalkcommand.setKeys(this.chatApi, this.openai_apikey, this.gemini_apikey, this.gemini_model, this.openai_model);
                    idletalkcommand.ExecuteIncoming(fromUUID, fromName, message, type, revision);
                } catch(Exception e) {
                    Console.WriteLine(e.Message);
                }
            }
        }
        // コマンド判定キーワード表。言語ファイルが再読み込みされたら
        // 作り直す (issue #200)。
        void BuildCommandDic() {
            var dic = new Dictionary<string, List<string>>();
            dic.Add("helpCommand", this.lang.Keywords("helpCommand"));
            dic.Add("manualJaCommand", this.lang.Keywords("manualJaCommand"));
            dic.Add("manualEnCommand", this.lang.Keywords("manualEnCommand"));
            dic.Add("manualCommand", this.lang.Keywords("manualCommand"));
            dic.Add("linkCommand", this.lang.Keywords("linkCommand"));
            dic.Add("galmojiConvCommand", this.lang.Keywords("galmojiConvCommand"));
            dic.Add("galmojiCommand", this.lang.Keywords("galmojiCommand"));
            dic.Add("sitCommand", this.lang.Keywords("sitCommand"));
            dic.Add("touchCommand", this.lang.Keywords("touchCommand"));
            dic.Add("restCommand", this.lang.Keywords("restCommand"));
            dic.Add("standCommand", this.lang.Keywords("standCommand"));
            dic.Add("followCommand", this.lang.Keywords("followCommand"));
            dic.Add("stopCommand", this.lang.Keywords("stopCommand"));
            dic.Add("teleportCommand", this.lang.Keywords("teleportCommand"));
            dic.Add("exitCommand", this.lang.Keywords("exitCommand"));
            dic.Add("groupCommand", this.lang.Keywords("groupCommand"));
            dic.Add("gotoHomeCommand", this.lang.Keywords("gotoHomeCommand"));
            dic.Add("chatModeCommand", this.lang.Keywords("chatModeCommand"));
            dic.Add("whereCommand", this.lang.Keywords("whereCommand"));
            dic.Add("channelChatCommand", this.lang.Keywords("channelChatCommand"));
            dic.Add("buttonClickCommand", this.lang.Keywords("buttonClickCommand"));
            dic.Add("forwardCommand", this.lang.Keywords("forwardCommand"));
            dic.Add("backCommand", this.lang.Keywords("backCommand"));
            dic.Add("rightCommand", this.lang.Keywords("rightCommand"));
            dic.Add("leftCommand", this.lang.Keywords("leftCommand"));
            dic.Add("loiterCommand", this.lang.Keywords("loiterCommand"));
            dic.Add("patrolPauseCommand", this.lang.Keywords("patrolPauseCommand"));
            dic.Add("patrolResumeCommand", this.lang.Keywords("patrolResumeCommand"));
            dic.Add("randomCommand", this.lang.Keywords("randomCommand"));
            dic.Add("animListCommand", this.lang.Keywords("animListCommand"));
            dic.Add("animCommand", this.lang.Keywords("animCommand"));
            dic.Add("danceCommand", this.lang.Keywords("danceCommand"));
            dic.Add("itemListCommand", this.lang.Keywords("itemListCommand"));
            dic.Add("attachCommand", this.lang.Keywords("attachCommand"));
            dic.Add("detachCommand", this.lang.Keywords("detachCommand"));
            dic.Add("inventoryCommand", this.lang.Keywords("inventoryCommand"));
            dic.Add("appearanceCommand", this.lang.Keywords("appearanceCommand"));
            dic.Add("shootCommand", this.lang.Keywords("shootCommand"));
            dic.Add("debugCommand", this.lang.Keywords("debugCommand"));
            dic.Add("versionCommand", this.lang.Keywords("versionCommand"));
            this.commandDic = dic;
            this.commandDicLangVersion = this.lang.Version;
        }

        bool commandSearch(UUID fromUUID, string fromName, string message ,int type) {
            this.lang.ReloadIfChanged();
            if (this.lang.Version != this.commandDicLangVersion)
                this.BuildCommandDic();
            var match = LegacyCommandMatcher.Match(message, this.nicknames, this.commandDic);
            if (match == null) return false;
            if (!LegacyCommandMatcher.ValidArguments(match)) {
                Console.WriteLine("security: legacy command=" + match.Command + " result=denied reason=arguments");
                return false;
            }
            var definition = IntentCatalog.LegacyPolicyDefinition(match);
            var speaker = this.IsOwner(fromUUID, fromName) ? SecurityTier.Owner
                : this.sharedFriends.IsFriend(fromUUID) ? SecurityTier.Friend : SecurityTier.Other;
            if (!IntentCatalog.Allowed(definition, speaker, type, addressed: true, this.security.Current)) {
                Console.WriteLine("security: legacy command=" + match.Command + " result=denied reason=permission");
                this.ReplyCommandDenied(fromUUID, message);
                return true;
            }
            string commandText = match.Text;
            if (match.Command == "channelChatCommand") commandText = "チャンネルチャット " + match.Arguments;
            if (match.Command == "buttonClickCommand")
                commandText = "ボタンクリック " + string.Join(" ", match.Arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            if (match.Command == "chatModeCommand" && match.Arguments.Equals("all", StringComparison.OrdinalIgnoreCase))
                commandText = "チャットモード 全レス";
            if (match.Command == "chatModeCommand" && match.Arguments.Equals("nominate", StringComparison.OrdinalIgnoreCase))
                commandText = "チャットモード 指名";
            MethodInfo? method = this.GetType().GetMethod(match.Command, BindingFlags.InvokeMethod | BindingFlags.NonPublic | BindingFlags.Instance);
            if (method == null) throw new InvalidOperationException("Command handler missing: " + match.Command);
            method.Invoke(this, new object[] {fromUUID, fromName, commandText, type});
            return true;
        }

        private void ReplyCommandDenied(UUID fromUUID, string message) {
            if (!this.security.Current.ReplyOnDenyEnabled) return;
            if (!this.denyReplyLimiter.TryAcquire(fromUUID.ToString(), DateTime.UtcNow)) {
                Console.WriteLine("security: command deny reply suppressed");
                return;
            }
            string language = DetectMessageLanguage(message) ?? this.lang.Language;
            try {
                this.mclient.Say(fromUUID, this.lang.GetFor(language, "reply.board_cannot"), 0, 1);
            } catch (Exception ex) {
                Console.WriteLine("security: command deny reply failed: " + ex.GetType().Name);
            }
        }

#region commands
        private PreparedL2Intent? PrepareConversationalL2(IntentL2Request request) {
            UUID target = UUID.Zero;
            var (summary, english) = request.Kind switch {
                "followCommand" => ("あなたの後を追いかける", "following you"),
                "gotoHomeCommand" => ("家に帰る", "going home"),
                "teleportCommand" => ("テレポート先: " + request.Argument, "teleporting to " + request.Argument),
                "groupCommand" => ("グループ変更先: " + request.Argument, "switching the group to " + request.Argument),
                "chatModeCommand" => ("チャットモード変更: " + request.Argument, "changing the chat mode to " + request.Argument),
                "randomCommand" => ("ランダム発言の変更: " + request.Argument, "turning random speech " + request.Argument),
                "attachCommand" => ("装着: " + request.Argument, "attaching " + request.Argument),
                "detachCommand" => ("解除: " + request.Argument, "detaching " + request.Argument),
                // UUIDは相手にも出さない (issue #163)。
                "sitCommand" => ("指定されたオブジェクトに座る", "sitting on the specified object"),
                "exitCommand" => ("終了してログアウトする", "logging out and exiting"),
                "patrolPauseCommand" => ("巡回を止める", "pausing patrol"),
                "patrolResumeCommand" => ("巡回を再開する", "resuming patrol"),
                _ => ("", "")
            };
            if (summary.Length == 0) return null;
            if (request.Kind == "gotoHomeCommand") {
                if (string.IsNullOrWhiteSpace(this.home) || !IntentL2Arguments.ValidLocation(this.home)) return null;
                request = request with { Argument = this.home };
            } else if (request.Kind is "groupCommand" or "attachCommand" or "detachCommand"
                    || (request.Kind == "followCommand" && request.Argument.Length > 0)
                    || (request.Kind == "teleportCommand"
                        && !IntentL2Arguments.ValidLocation(request.Argument))) {
                // 名前パラメータは候補選択で解決する (issue #163 第2段階)。
                // 完全一致1件・部分一致1件だけここで確定し、確認要約には
                // 正式名を出す。曖昧・該当なしは null を返し、呼び出し側
                // (IdleTalkCommand) が判定AI/聞き返しへ回す。
                var match = this.MatchNamedParameter(request.Kind, request.Argument);
                var candidate = match?.Single;
                Console.WriteLine(ParameterCandidates.Diagnostic(request.Kind,
                    match ?? ParameterCandidates.Empty(),
                    candidate != null ? "prepared" : "unresolved",
                    match?.Status.ToString() ?? "no-source"));
                if (candidate == null) return null;
                target = candidate.Id;
                (summary, english) = ParameterCandidates.Summary(request.Kind, candidate);
            } else if (request.Kind == "sitCommand") {
                if (!UUID.TryParse(request.Argument, out target) || target == UUID.Zero
                        || this.mclient.Network.CurrentSim == null
                        || !this.mclient.Network.CurrentSim.ObjectsPrimitives.Values.Any(p => p.ID == target)) return null;
            }
            return new PreparedL2Intent(request, summary, target, english);
        }

        // 名前パラメータの候補を実在リストから作る。UUIDは候補の
        // 中だけに保持し、LLMにも相手にも出さない。
        private ParameterCandidates.MatchResult? MatchNamedParameter(string kind, string query) {
            switch (kind) {
                case "followCommand": {
                    // 第三者への追従は同じリージョンにいる人だけ。
                    var sim = this.mclient.Network.CurrentSim;
                    if (sim == null) return null;
                    var avatars = sim.ObjectsAvatars.Values
                        .Where(av => av.ID != this.mclient.Self.AgentID)
                        .Select(av => (av.Name, av.ID)).ToArray();
                    return ParameterCandidates.Match(query, avatars,
                        stripHonorific: true);
                }
                case "groupCommand": {
                    if (this.mclient.GroupsCache == null || this.mclient.GroupsCache.Count == 0)
                        this.mclient.ReloadGroupsCache();
                    var cache = this.mclient.GroupsCache;
                    if (cache == null) return null;
                    (string Name, UUID Id)[] groups;
                    lock (cache) {
                        groups = cache.Values.Select(g => (g.Name, g.ID)).ToArray();
                    }
                    return ParameterCandidates.Match(query, groups);
                }
                case "teleportCommand": {
                    // 既知場所 (patrol.json の Askable な場所だけ)。
                    // 座標は候補に入れず、Id は内容ハッシュ。
                    var places = this.patrol.KnownPlaces();
                    return ParameterCandidates.MatchAliases(query,
                        places.Select(p => (p.DisplayName, p.Names, p.Id)));
                }
                case "attachCommand":
                case "detachCommand": {
                    var items = this.ConversationalItems();
                    if (items == null) return null;
                    return ParameterCandidates.Match(query,
                        items.Select(i => (i.Name, i.UUID)));
                }
                default:
                    return null;
            }
        }

        private InventoryItem[]? ConversationalItems() {
            var store = this.mclient.Inventory.Store;
            var root = store?.RootFolder;
            if (store == null || root == null) return null;
            var contents = store.GetContents(root.UUID);
            if (contents == null) return null;
            var folders = contents.OfType<InventoryFolder>().Where(f => f.Name == "Objects").ToArray();
            if (folders.Length != 1) return null;
            var items = this.FolderContentsSync(folders[0].UUID);
            if (items == null) return null;
            return items.OfType<InventoryItem>().ToArray();
        }

        // 実行時再検証: 候補確定時から状態が変わっていないか、
        // UUIDで実在リストを引き直す (名前では引き直さない)。
        private bool NamedTargetStillValid(string kind, UUID target) {
            if (target == UUID.Zero) return false;
            switch (kind) {
                case "followCommand": {
                    var sim = this.mclient.Network.CurrentSim;
                    return sim != null && sim.ObjectsAvatars.Values
                        .Any(av => av.ID == target);
                }
                case "groupCommand": {
                    var cache = this.mclient.GroupsCache;
                    if (cache == null) return false;
                    lock (cache) return cache.Values.Any(g => g.ID == target);
                }
                case "attachCommand":
                case "detachCommand": {
                    var items = this.ConversationalItems();
                    return items != null && items.Any(i => i.UUID == target);
                }
                default:
                    return false;
            }
        }

        private bool ExecuteConversationalL2(PreparedL2Intent prepared, UUID fromUUID, string fromName, int type) {
            var request = prepared.Request;
            switch (request.Kind) {
                case "followCommand":
                    if (request.Argument.Length == 0) {
                        this.followCommand(fromUUID, fromName, "", type);
                        return true;
                    }
                    // 第三者への追従。実行時再検証で対象がまだ
                    // 同じリージョンにいるかUUIDで確認する。
                    if (!this.NamedTargetStillValid(request.Kind, prepared.Target)) {
                        Console.WriteLine("intent: param-candidates kind=followCommand result=denied reason=target-invalid-at-execute");
                        return false;
                    }
                    this.StartFollow(prepared.Target, fromUUID, fromName, "", type);
                    return true;
                case "gotoHomeCommand":
                case "teleportCommand": {
                    string destination = request.Argument;
                    if (request.Kind == "teleportCommand"
                            && request.Argument == "candidate") {
                        // 既知場所: 実行時に設定を引き直し、内容ハッシュが
                        // 一致する場所だけへ行く (設定変更・すり替え防止)。
                        var place = this.patrol.KnownPlaceById(prepared.Target);
                        if (place == null) {
                            Console.WriteLine("intent: param-candidates kind=teleportCommand result=denied reason=target-invalid-at-execute");
                            return false;
                        }
                        destination = place.Destination;
                    }
                    if (!IntentL2Arguments.ValidLocation(destination)) return false;
                    if (request.Kind == "gotoHomeCommand" && this.home != request.Argument) return false;
                    this.patrol.SuspendForManualMove();
                    this.loiter = false;
                    this.explicitLoiter = false;
                    this.stopDance();
                    this.dancing = false;
                    this.standupcommand.setCurrentAnims(this.currentAnims);
                    this.standupcommand.Execute(fromUUID, fromName, "", type);
                    return this.teleportcommand.TryTeleport(destination, fromUUID, type);
                }
                case "groupCommand":
                    if (!this.NamedTargetStillValid(request.Kind, prepared.Target)) {
                        Console.WriteLine("intent: param-candidates kind=groupCommand result=denied reason=target-invalid-at-execute");
                        return false;
                    }
                    return this.ActivateConversationalGroup(prepared.Target);
                case "chatModeCommand":
                    this.chatModeCommand(fromUUID, fromName, request.Argument, type);
                    return true;
                case "randomCommand":
                    this.randomCommand(fromUUID, fromName, request.Argument, type);
                    return true;
                case "attachCommand":
                case "detachCommand": {
                    var item = this.ConversationalItems()?
                        .FirstOrDefault(i => i.UUID == prepared.Target);
                    if (item == null) {
                        Console.WriteLine("intent: param-candidates kind=" + request.Kind + " result=denied reason=target-invalid-at-execute");
                        return false;
                    }
                    if (request.Kind == "attachCommand") this.mclient.Appearance.Attach(item, AttachmentPoint.Default);
                    else this.mclient.Appearance.Detach(item);
                    return true;
                }
                case "sitCommand":
                    // 実行時再検証: 同じシムに存在するか、距離上限内か、
                    // 占有されていないか (権限は呼び出し側で再確認済み)。
                    if (!this.SitTargetStillValid(prepared.Target)) {
                        Console.WriteLine("intent: sit-candidates skipped reason=target-invalid-at-execute");
                        return false;
                    }
                    this.standupcommand.setCurrentAnims(this.currentAnims);
                    this.standupcommand.Execute(fromUUID, fromName, "", type);
                    this.RequestSitAndVerify(prepared.Target, fromUUID, type,
                        "sitCommand");
                    this.HoldPosture("sitCommand");
                    return true;
                case "patrolPauseCommand":
                    if (!IsOwner(fromUUID, fromName)) return false;
                    this.patrol.Pause();
                    return true;
                case "patrolResumeCommand":
                    if (!IsOwner(fromUUID, fromName)) return false;
                    this.patrol.Resume();
                    return true;
                case "exitCommand":
                    if (!IsOwner(fromUUID, fromName)) return false;
                    // 確認への返信を送ってから終了する。
                    _ = Task.Run(async () => {
                        await Task.Delay(TimeSpan.FromSeconds(3));
                        this.exitApp();
                    });
                    return true;
                default:
                    return false;
            }
        }

        private readonly object conversationalGroupGate = new();
        private bool ActivateConversationalGroup(UUID group) {
            lock (this.conversationalGroupGate) {
                var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                EventHandler<PacketReceivedEventArgs> callback = (_, e) => {
                    var packet = (AgentDataUpdatePacket)e.Packet;
                    if (packet.AgentData.AgentID == this.mclient.Self.AgentID
                            && packet.AgentData.ActiveGroupID == group) {
                        completed.TrySetResult();
                    }
                };
                this.mclient.Network.RegisterCallback(PacketType.AgentDataUpdate, callback);
                try {
                    this.mclient.Groups.ActivateGroup(group);
                    bool ok = completed.Task.Wait(TimeSpan.FromSeconds(30));
                    if (ok) {
                        this.manualGroupId = group.ToString();
                        this.PersistRuntimeState(force: true);
                    }
                    return ok;
                } finally {
                    this.mclient.Network.UnregisterCallback(PacketType.AgentDataUpdate, callback);
                }
            }
        }

        void helpCommand(UUID fromUUID, string fromName, string message ,int type) {
            string commandList = Constants.COMMANDS;
            this.mclient.Say(fromUUID, commandList, 0, type, false);
        }
        void manualCommand(UUID fromUUID, string fromName, string message ,int type) {
            createnotecardcommand.Execute(fromUUID, fromName, message, type);
        }
        void manualJaCommand(UUID fromUUID, string fromName, string message ,int type) {
            createnotecardcommand.Execute(fromUUID, fromName, message, type, "ja");
        }
        void manualEnCommand(UUID fromUUID, string fromName, string message ,int type) {
            createnotecardcommand.Execute(fromUUID, fromName, message, type, "en");
        }
        void linkCommand(UUID fromUUID, string fromName, string message ,int type) {
            idletalkcommand.ReplyRandomTopicLink(fromUUID, message, type);
        }
        void galmojiConvCommand(UUID fromUUID, string fromName, string message ,int type) {
            var arr1 = message.Split(' ');
            if (arr1.Length == 1) {
                string mes = "引数を指定してください";
                this.mclient.Say(fromUUID, mes, 0, type);
                return;
            }
            this.mclient.Say(fromUUID, this.mclient.GetGalMoji(arr1[arr1.Length-1]), 0, type);
        }
        void galmojiCommand(UUID fromUUID, string fromName, string message ,int type) {
            string mes = "";
            string arg = message.ToLower();
            if (arg.Contains("on")) {
                this.mclient.galMojiMode = true;
                mes = "ギャル文字をONにしました。OFFにするとき「" + this.nicknames[0] + "ギャル文字 OFF」と命令してください。";
            } else if (arg.Contains("off")) {
                this.mclient.galMojiMode = false;
                mes = "ギャル文字をOFFにしました。ONにするとき「" + this.nicknames[0] + "ギャル文字 ON」と命令してください。";
            }
            this.mclient.Say(fromUUID, mes, 0, type);
        }
        void sitCommand(UUID fromUUID, string fromName, string message ,int type) {
            var arr1 = message.Split(' ');
            if (arr1.Length == 1) {
                string mes = "UUIDを指定してください";
                this.mclient.Say(fromUUID, mes, 0, type);
                return;
            }
            standupcommand.setCurrentAnims(this.currentAnims);
            standupcommand.Execute(fromUUID, fromName, message, type);

            string target_uuid_string = arr1[arr1.Length-1];
            UUID target = new UUID(target_uuid_string);
            this.RequestSitAndVerify(target, fromUUID, type, "sitCommand");
            this.HoldPosture("sitCommand");
        }
        void touchCommand(UUID fromUUID, string fromName, string message ,int type) {
            var arr1 = message.Split(' ');
            if (arr1.Length == 1) {
                string mes = "UUIDを指定してください";
                this.mclient.Say(fromUUID, mes, 0, type);
                return;
            }

            string target_uuid_string = arr1[arr1.Length-1];
            UUID target;
            if (UUID.TryParse(target_uuid_string, out target)) {
                Primitive targetPrim = this.mclient.Network.CurrentSim.ObjectsPrimitives.Values.FirstOrDefault(
                    prim => prim.ID == target
                );

                if (targetPrim != null) {
                    this.mclient.Self.Touch(targetPrim.LocalID);
                } else {
                    string mes = "オブジェクトが見つかりませんでした";
                    this.mclient.Say(fromUUID, mes, 0, type);
                }
            }
        }
        void restCommand(UUID fromUUID, string fromName, string message ,int type) {
            if (String.IsNullOrEmpty(this.bed)) {
                string mes = "ベッドがありません・・・";
                this.mclient.Say(fromUUID, mes, 0, type);
                return;
            }
            string target_uuid_string = this.bed;
            UUID target = new UUID(target_uuid_string);
            this.RequestSitAndVerify(target, fromUUID, type, "rest");
            this.HoldPosture("rest");
        }
        void standCommand(UUID fromUUID, string fromName, string message ,int type) {
            // ダンスパッド/座席から降りる。姿勢保持を解き、ダンス
            // 状態も止めてから StandupCommand (アニメ停止+Self.Stand)
            // を通す。自律行動がすぐ座り直さないよう dancing も落とす。
            this.ReleasePosture("stand");
            this.stopDance();
            this.dancing = false;
            standupcommand.setCurrentAnims(this.currentAnims);
            standupcommand.Execute(fromUUID, fromName, message, type);
            Console.WriteLine("stand: executed reason=request");
        }
        void followCommand(UUID fromUUID, string fromName, string message ,int type) {
            this.StartFollow(fromUUID, fromUUID, fromName, message, type);
        }
        // 追従対象をUUIDで保持して追従を始める。話者本人でも
        // 第三者 (候補選択で確定したUUID) でも同じ経路。
        void StartFollow(UUID targetId, UUID fromUUID, string fromName, string message ,int type) {
            this.ReleasePosture("follow");
            this.loiter = false;
            this.explicitLoiter = false;
            this.stopDance();
            this.mclient.Self.AutoPilotCancel();
            standupcommand.setCurrentAnims(this.currentAnims);
            standupcommand.Execute(fromUUID, fromName, message, type);
            this.followTargetId = targetId;
        }
        void stopCommand(UUID fromUUID, string fromName, string message ,int type) {
            this.ReleasePosture("stop");
            this.followTargetId = UUID.Zero;
            this.loiter = false;
            this.explicitLoiter = false;
            this.stopDance();
            this.dancing = false;
            standupcommand.setCurrentAnims(this.currentAnims);
            standupcommand.Execute(fromUUID, fromName, message, type);
            this.mclient.Self.AutoPilotCancel();
        }
        void teleportCommand(UUID fromUUID, string fromName, string message ,int type) {
            this.ReleasePosture("teleport");
            this.patrol.SuspendForManualMove();
            this.loiter = false;
            this.explicitLoiter = false;
            this.stopDance();
            this.dancing = false;
            var arr1 = message.Split(' ');
            if (arr1.Length == 1) {
                string mes = "宛先をsim名/x/y/zで指定してください";
                this.mclient.Say(fromUUID, mes, 0, type);
                return;
            }

            standupcommand.setCurrentAnims(this.currentAnims);
            standupcommand.Execute(fromUUID, fromName, message, type);
            string target = arr1[arr1.Length-1];
            Console.WriteLine(target);

            teleportcommand.setTarget(target);
            teleportcommand.Execute(fromUUID, fromName, message, type);
        }
        void exitCommand(UUID fromUUID, string fromName, string message ,int type) {
            if (!IsOwner(fromUUID, fromName)) {
                string mes = "Exit order revoked.";
                this.mclient.Say(fromUUID, mes, 0, type);
                return;
            }
            this.exitApp();
        }
        void groupCommand(UUID fromUUID, string fromName, string message ,int type) {
            // グループタグに関係しそうなとこ
            // https://github.com/cinderblocks/libremetaverse/blob/e26ae695fed27e43a510a85d786abbac2552d051/Programs/examples/TestClient/Commands/Groups/GroupRolesCommand.cs
            // https://github.com/cinderblocks/libremetaverse/blob/e26ae695fed27e43a510a85d786abbac2552d051/Programs/examples/TestClient/Commands/Groups/ActivateGroupCommand.cs
            //string groupName = "泪橋";

            var arr1 = message.Split(' ');
            if (arr1.Length == 1) {
                string mes = "グループ名を指定してください";
                this.mclient.Say(fromUUID, mes, 0, type);
                return;
            }
            string groupName = arr1[arr1.Length-1];
            this.ActivateGroupByName(groupName);
        }
        // グループ名からアクティブグループを設定する。成功したら true。
        bool ActivateGroupByName(string groupName) {
            Console.WriteLine(groupName);
            // グループに所属していないBOTでも詰まらないよう、
            // 取得待ちは GroupName2UUID 側の10秒・設定待ちは30秒で打ち切る
            UUID groupUUID = this.mclient.GroupName2UUID(groupName);
            Console.WriteLine(groupUUID);
            if (UUID.Zero == groupUUID) {
                Console.WriteLine("group not found: " + groupName);
                return false;
            }
            EventHandler<PacketReceivedEventArgs> pcallback = AgentDataUpdateHandler;
            this.mclient.Network.RegisterCallback(PacketType.AgentDataUpdate, pcallback);
            Console.WriteLine("setting " + groupName + " as active group");
            this.mclient.Groups.ActivateGroup(groupUUID);
            GroupsEvent.WaitOne(30000, false);
            this.mclient.Network.UnregisterCallback(PacketType.AgentDataUpdate, pcallback);
            GroupsEvent.Reset();
            if (String.IsNullOrEmpty(activeGroup)) {
                Console.WriteLine(this.mclient.ToString() + " failed to activate the group " + groupName);
                return false;
            }
            Console.WriteLine("active group: " + activeGroup);
            return true;
        }
        void gotoHomeCommand(UUID fromUUID, string fromName, string message ,int type) {
            this.patrol.SuspendForManualMove();
            this.loiter = false;
            this.explicitLoiter = false;
            this.stopDance();
            this.dancing = false;
            string mes = "お家へ帰りまーす！";
            if (String.IsNullOrEmpty(this.home)) {
                mes = "お家がありません・・・";
                this.mclient.Say(fromUUID, mes, 0, type);
                return;
            }
            this.mclient.Say(fromUUID, mes, 0, type);

            standupcommand.setCurrentAnims(this.currentAnims);
            standupcommand.Execute(fromUUID, fromName, message, type);

            //this.mclient.Self.GoHome();
            string target = this.home;
            teleportcommand.setTarget(target);
            teleportcommand.Execute(fromUUID, fromName, message, type);
        }
        void setHomeCommand(UUID fromUUID, string fromName, string message ,int type) {
            this.mclient.Self.SetHome();
            string mes = "ここをホームに設定しました";
            this.mclient.Say(fromUUID, mes, 0, type);
        }
        // 人が多い・チャットが荒いときは指名モード、静かになったら全レスへ自動切替。
        // 判定は2系統: (1) ObjectsAvatars で20m以内の人数 8人以上
        // (2) チャット履歴: 直近1分で15発言以上、または直近5分の発言者6人以上
        // (スパムやイベントの大量発言対策)。戻るのは両方とも静かなときだけ。
        // 手動切替は1時間尊重する。
        void AutoChatMode() {
            if (DateTime.UtcNow < this.chatModeManualUntil) return;
            var sim = this.mclient.Network.CurrentSim;
            if (sim == null) return;
            Vector3 me = this.mclient.Self.SimPosition;
            int count = sim.ObjectsAvatars.Values.Count(av =>
                av.ID != this.mclient.Self.AgentID
                && Vector3.Distance(av.Position, me) <= 20);
            DateTime now = DateTime.UtcNow;
            int msgsPerMin, speakers;
            lock (this.recentChatTimes) {
                this.recentChatTimes.RemoveAll(t => (now - t).TotalMinutes > 1);
                msgsPerMin = this.recentChatTimes.Count;
                var stale = this.recentSpeakers.Where(kv => (now - kv.Value).TotalMinutes > 5)
                    .Select(kv => kv.Key).ToList();
                foreach (var k in stale) this.recentSpeakers.Remove(k);
                speakers = this.recentSpeakers.Count;
            }
            bool crowded = count >= 8 || msgsPerMin >= 15 || speakers >= 6;
            bool quiet = count <= 4 && msgsPerMin < 5 && speakers <= 3;
            if (crowded && !this.quietMode) {
                this.quietMode = true;
                Console.WriteLine("quiet mode: on (avatars=" + count
                    + " msgs/min=" + msgsPerMin + " speakers=" + speakers + ")");
            } else if (quiet && this.quietMode) {
                this.quietMode = false;
                Console.WriteLine("quiet mode: off");
            }
            if (crowded && this.chatMode == ChatMode.All) {
                this.chatMode = ChatMode.Nominate;
                Console.WriteLine("chat mode: auto -> Nominate (avatars=" + count
                    + " msgs/min=" + msgsPerMin + " speakers=" + speakers + ")");
            } else if (quiet && this.chatMode == ChatMode.Nominate) {
                this.chatMode = ChatMode.All;
                Console.WriteLine("chat mode: auto -> All (avatars=" + count
                    + " msgs/min=" + msgsPerMin + " speakers=" + speakers + ")");
            }
        }
        // イベントエリア (patrol.json で EventSitOnCrowd=true の場所、
        // かつ全体設定 event-crowd.json の mode が shadow/on) での
        // 混雑検知。30秒ごとに周囲20mの人数を数え (数字だけ)、
        // EventCrowdWatch の状態機械へ渡す。イベントと判断したら:
        // 進行中の自律うろうろを止め、集まりの重心から遠い椅子
        // (端っこ) に座る。ランダム発言は eventCrowdActive の間
        // ループ側で止める。会話で明示的に頼まれた移動
        // (explicitLoiter) は止めない (人の頼みが優先)。
        // 人が減って終了したら、座ったまま通常の自律行動へ戻す
        // (次の行動選択で自然に動き出す)。
        private void CheckEventCrowd() {
            var config = this.eventCrowdConfig.Current;
            var place = this.patrol.CurrentPlace();
            // 場所の振る舞い: Sit (端で座る) か Join (はっちゃけ) か。
            // 両フラグ true は安全側の Sit 優先で警告を出す (排他)。
            bool placeConflict = false;
            var placeMode = place == null
                ? EventCrowdPlaceMode.None
                : EventCrowdWatch.ResolvePlaceMode(
                    place.EventSitOnCrowd, place.EventJoinOnCrowd,
                    out placeConflict);
            if (place != null && placeConflict
                    && this.eventCrowdConflictWarnedPlace != place.Name) {
                this.eventCrowdConflictWarnedPlace = place.Name;
                Console.WriteLine("event crowd: both sit and join flags set, using sit (safe side)");
            }
            if (config.Mode == EventCrowdMode.Off
                    || place == null || placeMode == EventCrowdPlaceMode.None) {
                if (this.eventCrowdActive || this.eventJoinActive) {
                    this.eventCrowdActive = false;
                    this.eventJoinActive = false;
                    Console.WriteLine("event crowd: ended reason=place-or-config-changed");
                }
                this.eventCrowdShadowActive = false;
                this.eventCrowd.Reset();
                this.eventCrowdPlaceName = "";
                return;
            }
            if (this.eventCrowdPlaceName != place.Name) {
                this.eventCrowd.Reset();
                this.eventCrowdActive = false;
                this.eventJoinActive = false;
                this.eventCrowdShadowActive = false;
                this.eventCrowdPlaceName = place.Name;
            }
            // 感度プリセットが変わったら、イベント中でないときに
            // 判定器を作り直す (進行中のイベントは途中で変えない)。
            if (!this.eventCrowd.Active
                    && this.eventCrowd.Thresholds != config.Thresholds) {
                this.eventCrowd = new EventCrowdWatch(config.Thresholds);
            }
            DateTime now = DateTime.UtcNow;
            if (now - this.lastEventCrowdSample
                    < EventCrowdWatch.SampleInterval - TimeSpan.FromSeconds(5)) return;
            this.lastEventCrowdSample = now;
            var sim = this.mclient.Network.CurrentSim;
            if (sim == null) return;
            Vector3 me = this.mclient.Self.SimPosition;
            int count = sim.ObjectsAvatars.Values.Count(av =>
                av.ID != this.mclient.Self.AgentID
                && Vector3.Distance(av.Position, me) <= 20);
            var transition = this.eventCrowd.Observe(count, now);
            bool shadow = config.Mode == EventCrowdMode.Shadow;
            // データ取り: 対象場所にいる間、5分ごとに人数の要約を
            // 残す (数字だけ)。shadow でも on でも同じ形で残し、
            // 後から別のプリセットでも再判定できるようにする。
            if (now - this.lastEventCrowdSummary >= TimeSpan.FromMinutes(5)) {
                this.lastEventCrowdSummary = now;
                Console.WriteLine("event crowd: sample mode=" + config.Mode
                    + " sensitivity=" + config.Sensitivity
                    + " avatars=" + this.eventCrowd.LastCount
                    + " windowMin=" + this.eventCrowd.WindowMin
                    + " windowMax=" + this.eventCrowd.WindowMax
                    + " baseline=" + this.eventCrowd.LastBaseline
                    + " active=" + this.eventCrowd.Active);
            }
            if (transition == EventCrowdTransition.Entered) {
                if (shadow) {
                    // 影モード: 判断だけ。行動はしない。
                    this.eventCrowdShadowActive = true;
                    Console.WriteLine("event crowd: shadow detected avatars=" + count
                        + " baseline=" + this.eventCrowd.LastEnterBaseline
                        + " sensitivity=" + config.Sensitivity
                        + " (no action)");
                } else if (placeMode == EventCrowdPlaceMode.Join) {
                    // はっちゃけモード: 端で座らず、集まりへ寄って
                    // 一緒に盛り上がる (JoinCrowd)。ランダム発言は
                    // 止めない。既存 quietMode が立っている間は
                    // AutonomousBehavior 側で盛り上がり行動を抑える。
                    this.eventJoinActive = true;
                    Console.WriteLine("event crowd: join detected avatars=" + count
                        + " baseline=" + this.eventCrowd.LastEnterBaseline
                        + ", joining the crowd");
                    this.JoinCrowd();
                } else {
                    this.eventCrowdActive = true;
                    Console.WriteLine("event crowd: detected avatars=" + count
                        + " baseline=" + this.eventCrowd.LastEnterBaseline
                        + ", stopping loiter and sitting at the edge");
                    this.StopLoiterForEvent();
                    if (this.mclient.Self.SittingOn == 0 && !this.dancing
                            && this.followTargetId == UUID.Zero) {
                        this.sitChairAtEdge();
                    }
                }
            } else if (transition == EventCrowdTransition.Exited) {
                if (this.eventCrowdShadowActive) {
                    this.eventCrowdShadowActive = false;
                    Console.WriteLine("event crowd: shadow ended avatars=" + count);
                }
                this.eventCrowdActive = false;
                this.eventJoinActive = false;
                Console.WriteLine("event crowd: ended avatars=" + count);
            } else if (this.eventCrowdActive) {
                // イベント中は自律うろうろを回さない (明示の頼みは除く)
                if (this.loiter && !this.explicitLoiter) this.StopLoiterForEvent();
            }
        }

        // プロフィール管理 (profile.json) の定期確認。
        // ログイン後しばらくしてから、ファイル内容が前回適用時と
        // 変わっているときだけ適用する。流れは:
        // 自分の現行プロフィールを問い合わせ→指定項目だけ差し替え
        // →差分だけ送信→少し待って再取得し反映を確認する。
        // 取得できなければ送信しない (空で潰さないための大原則)。
        private void CheckProfile() {
            var config = this.profileConfig.Current;
            if (config == null) return;
            if (!config.HasPropertiesChange && !config.HasInterestsChange) {
                if (this.profileAppliedHash != this.profileConfig.CurrentHash) {
                    this.profileAppliedHash = this.profileConfig.CurrentHash;
                    Console.WriteLine("profile: config has no managed fields, nothing to apply");
                }
                return;
            }
            if (!this.mclient.Network.Connected
                    || this.mclient.Self.AgentID == UUID.Zero) return;
            DateTime now = DateTime.UtcNow;
            if (this.profileStage == 1) {
                // 取得待ち。プロフィール側が届いていれば、興味側は
                // 少し待ってから無しで進む (興味だけ見送る)。
                bool interestsSettled = this.profileFetchedInterests != null
                    || now - this.profileStageSince > TimeSpan.FromSeconds(5)
                    || !(this.profilePending?.HasInterestsChange ?? false);
                if (this.profileFetched != null && interestsSettled) {
                    this.ApplyFetchedProfile();
                } else if (now - this.profileStageSince > TimeSpan.FromSeconds(15)) {
                    Console.WriteLine("profile: fetch timed out, will retry later");
                    this.profileStage = 0;
                    this.profileNextAttempt = now.AddMinutes(5);
                }
                return;
            }
            if (this.profileStage == 2) {
                if (now - this.profileStageSince > TimeSpan.FromSeconds(20)) {
                    Console.WriteLine("profile: verify reply not received");
                    this.profileStage = 0;
                }
                return;
            }
            if (this.profileConfig.CurrentHash == this.profileAppliedHash) return;
            if (now < this.profileNextAttempt) return;
            // ログイン直後のバーストを避け、少し置いてから始める。
            this.profilePending = config;
            this.profilePendingHash = this.profileConfig.CurrentHash;
            this.profileFetched = null;
            this.profileFetchedInterests = null;
            this.profileStage = 1;
            this.profileStageSince = now;
            try {
                this.mclient.Avatars.RequestAvatarProperties(this.mclient.Self.AgentID);
                Console.WriteLine("profile: requested own current profile");
            } catch (Exception ex) {
                Console.WriteLine("profile: request failed: " + ex.GetType().Name);
                this.profileStage = 0;
                this.profileNextAttempt = now.AddMinutes(5);
            }
        }

        private void OnOwnProfilePropertiesReply(object? sender, AvatarPropertiesReplyEventArgs e) {
            if (e.AvatarID != this.mclient.Self.AgentID) return;
            if (this.profileStage == 1) {
                this.profileFetched = e.Properties;
                LogProfileValues("profile: current", e.Properties);
            } else if (this.profileStage == 2 && this.profileDesired != null) {
                LogProfileValues("profile: after update", e.Properties);
                var desired = this.profileDesired.Value;
                bool match = string.Equals(e.Properties.AboutText ?? "", desired.AboutText ?? "", StringComparison.Ordinal)
                    && string.Equals(e.Properties.ProfileURL ?? "", desired.ProfileURL ?? "", StringComparison.Ordinal)
                    && string.Equals(e.Properties.FirstLifeText ?? "", desired.FirstLifeText ?? "", StringComparison.Ordinal);
                Console.WriteLine(match
                    ? "profile: verified, values match"
                    : "profile: verify mismatch (may still be propagating; check again later)");
                this.profileStage = 0;
                this.profileDesired = null;
                this.profileDesiredInterests = null;
            }
        }

        private void OnOwnProfileInterestsReply(object? sender, AvatarInterestsReplyEventArgs e) {
            if (e.AvatarID != this.mclient.Self.AgentID) return;
            if (this.profileStage == 1) {
                this.profileFetchedInterests = e.Interests;
                Console.WriteLine("profile: current interests languagesBytes="
                    + Encoding.UTF8.GetByteCount(e.Interests.LanguagesText ?? "")
                    + " skillsBytes=" + Encoding.UTF8.GetByteCount(e.Interests.SkillsText ?? "")
                    + " wantToBytes=" + Encoding.UTF8.GetByteCount(e.Interests.WantToText ?? "")
                    + " skillsMask=" + e.Interests.SkillsMask
                    + " wantToMask=" + e.Interests.WantToMask);
            } else if (this.profileStage == 2 && this.profileDesiredInterests != null) {
                var desired = this.profileDesiredInterests.Value;
                bool match = string.Equals(e.Interests.LanguagesText ?? "", desired.LanguagesText ?? "", StringComparison.Ordinal)
                    && string.Equals(e.Interests.SkillsText ?? "", desired.SkillsText ?? "", StringComparison.Ordinal)
                    && string.Equals(e.Interests.WantToText ?? "", desired.WantToText ?? "", StringComparison.Ordinal)
                    && e.Interests.SkillsMask == desired.SkillsMask
                    && e.Interests.WantToMask == desired.WantToMask;
                Console.WriteLine(match
                    ? "profile: interests verified, values match"
                    : "profile: interests verify mismatch (may still be propagating)");
            }
        }

        // 本人の公開プロフィールなので、値はそのままログに残す
        // (初回の診断で目視確認できるように)。UUIDは出さない。
        private static void LogProfileValues(string prefix, Avatar.AvatarProperties p) {
            Console.WriteLine(prefix
                + " aboutBytes=" + Encoding.UTF8.GetByteCount(p.AboutText ?? "")
                + " url=[" + (p.ProfileURL ?? "") + "]"
                + " hasImage=" + (p.ProfileImage != UUID.Zero)
                + " hasPartner=" + (p.Partner != UUID.Zero));
            Console.WriteLine(prefix + " about=[" + (p.AboutText ?? "") + "]");
            Console.WriteLine(prefix + " firstLife=[" + (p.FirstLifeText ?? "") + "]");
        }

        // 取得できた現行値へ設定を差し替えて、差分だけ送る。
        private void ApplyFetchedProfile() {
            var config = this.profilePending;
            var current = this.profileFetched;
            this.profileStage = 0;
            if (config == null || current == null) return;
            var props = current.Value;
            var (merged, changed) = ProfileMerge.MergeProperties(props, config);
            List<string> changedInterests = new List<string>();
            Avatar.Interests? mergedInterests = null;
            if (config.HasInterestsChange) {
                if (this.profileFetchedInterests != null) {
                    var result = ProfileMerge.MergeInterests(
                        this.profileFetchedInterests.Value, config);
                    mergedInterests = result.Merged;
                    changedInterests = result.Changed;
                } else {
                    Console.WriteLine("profile: interests reply not received, skipping interests update");
                }
            }
            if (changed.Count == 0 && changedInterests.Count == 0) {
                Console.WriteLine("profile: already up to date");
                this.profileAppliedHash = this.profilePendingHash;
                return;
            }
            try {
                bool sentProperties = false;
                if (changed.Count > 0) {
                    bool needsFirstLife = changed.Contains("firstLifeText");
                    if (needsFirstLife) {
                        // 全体送信 (UDP) は画像・パートナーも含む。
                        // 取得値の画像が空なら取得欠けの疑いがある
                        // ため送らない (実在する画像を消さない)。
                        if (props.ProfileImage == UUID.Zero) {
                            Console.WriteLine("profile: fetched image is empty; skipping full update to avoid wiping (firstLifeText not applied)");
                            changed.Remove("firstLifeText");
                            if (changed.Count > 0) {
                                SendProfileAboutUrl(merged);
                                sentProperties = true;
                            }
                        } else {
                            this.mclient.Self.UpdateProfile(merged);
                            sentProperties = true;
                            Console.WriteLine("profile: sent full update fields=" + string.Join(",", changed));
                        }
                    } else {
                        SendProfileAboutUrl(merged);
                        sentProperties = true;
                    }
                }
                if (changedInterests.Count > 0 && mergedInterests != null) {
                    this.mclient.Self.UpdateInterests(mergedInterests.Value);
                    Console.WriteLine("profile: sent interests update fields=" + string.Join(",", changedInterests));
                }
                this.profileAppliedHash = this.profilePendingHash;
                if (sentProperties || changedInterests.Count > 0) {
                    // 反映確認: 伝播を少し待ってから再取得する。
                    this.profileDesired = merged;
                    this.profileDesiredInterests = mergedInterests;
                    this.profileStage = 2;
                    this.profileStageSince = DateTime.UtcNow;
                    Task.Run(() => {
                        Thread.Sleep(3000);
                        if (this.profileStage != 2) return;
                        try {
                            this.mclient.Avatars.RequestAvatarProperties(this.mclient.Self.AgentID);
                        } catch (Exception ex) {
                            Console.WriteLine("profile: verify request failed: " + ex.GetType().Name);
                            this.profileStage = 0;
                        }
                    });
                }
            } catch (Exception ex) {
                Console.WriteLine("profile: update failed: " + ex.GetType().Name + ": " + ex.Message);
                this.profileNextAttempt = DateTime.UtcNow.AddMinutes(5);
            }
        }

        // 自己紹介文・URLだけの送信はHTTP経路を使う (画像等を
        // 触らないため、取得欠けがあっても安全)。
        private void SendProfileAboutUrl(Avatar.AvatarProperties merged) {
            _ = this.mclient.Self.UpdateProfileAsync(merged, CancellationToken.None)
                .ContinueWith(t => {
                    if (t.IsFaulted)
                        Console.WriteLine("profile: about/url update failed: "
                            + (t.Exception?.InnerException?.GetType().Name ?? "error"));
                }, TaskScheduler.Default);
            Console.WriteLine("profile: sent about/url update");
        }

        // オーナーの「イベントじゃない」による誤検知の解除。
        // 通知とは別機能で、オーナーがその場で言ったときだけ
        // 通常へ戻す手段として残す (2027-01-01、通知廃止と同時に
        // 残す判断)。
        // 本人確認は既存のオーナー判定 (OwnerIdentity: UUID優先、
        // 未設定時は名前) と同じ基準で、フレーズ自体は合言葉では
        // ない (本人が言ったときだけ効く)。公開チャットでも受け
        // 付けるが、効くのは本人の発言だけなので、周囲が真似を
        // しても何も起きない。イベント中でなければ何もしない。
        internal static bool IsEventCrowdOverridePhrase(string? message) {
            if (string.IsNullOrWhiteSpace(message)) return false;
            string m = message.Trim();
            return m.Contains("イベントじゃない")
                || m.Contains("イベントではない")
                || string.Equals(m, "not an event", StringComparison.OrdinalIgnoreCase);
        }

        private bool TryEventCrowdOverride(UUID fromUUID, string fromName,
                string message, int type) {
            if (!IsEventCrowdOverridePhrase(message)) return false;
            if (!OwnerIdentity.Matches(fromUUID, fromName, this.owner, this.ownerUuid))
                return false;
            if (!this.eventCrowd.Active) return false;
            bool wasShadow = this.eventCrowdShadowActive;
            this.eventCrowd.ForceExit(DateTime.UtcNow);
            this.eventCrowdActive = false;
            this.eventJoinActive = false;
            this.eventCrowdShadowActive = false;
            Console.WriteLine("event crowd: owner override, back to normal"
                + (wasShadow ? " (was shadow)" : ""));
            string mes = this.lang.Language == "en"
                ? "Got it, not an event. I'm back to normal."
                : "わかった、イベントじゃないんだね。通常に戻るね。";
            this.mclient.Say(fromUUID, mes, 0, type);
            return true;
        }

        private void StopLoiterForEvent() {
            if (!this.loiter) return;
            this.loiter = false;
            this.loiterTargetPos = null;
            this.mclient.Self.AutoPilotCancel();
        }

        // はっちゃけモード: 集まりの重心近くへ寄る。座っていたら
        // 立ち上がり、重心から約3m (自分側) の空いた点へ歩く。
        // 既に近ければ動かない。目標点が他のアバターで塞がれて
        // いたら無理に割り込まない (ChooseJoinTarget)。
        // 扱うのは座標と人数の数字だけで、名前・UUIDは出さない。
        private void JoinCrowd() {
            if (this.dancing || this.followTargetId != UUID.Zero) return;
            var sim = this.mclient.Network.CurrentSim;
            if (sim == null) return;
            Vector3 me = this.mclient.Self.SimPosition;
            var avatars = sim.ObjectsAvatars.Values.Where(av =>
                av.ID != this.mclient.Self.AgentID
                && Vector3.Distance(av.Position, me) <= 20).ToList();
            if (avatars.Count == 0) return;
            var centroid = (X: avatars.Average(a => a.Position.X),
                            Y: avatars.Average(a => a.Position.Y));
            var others = avatars.Select(a => (a.Position.X, a.Position.Y)).ToList();
            var target = EventCrowdWatch.ChooseJoinTarget(
                (me.X, me.Y), centroid, others);
            if (target == null) {
                Console.WriteLine("event crowd: join already near the crowd or no open spot");
                return;
            }
            if (this.mclient.Self.SittingOn != 0) {
                standupcommand.setCurrentAnims(this.currentAnims);
                standupcommand.Execute(UUID.Zero, "", "", 0);
            }
            Console.WriteLine("event crowd: join moving toward the crowd");
            this.loiter = true;
            this.explicitLoiter = false;
            this.IssueLoiterMove(new Vector3(target.Value.X, target.Value.Y, me.Z));
        }

        // 集まりの重心から一番遠い椅子に座る (端っこで座る)。
        // 椅子がなければ通常の近い椅子、それもなければその場で
        // idle に倒す (探し回ってうろうろし続けない)。
        private void sitChairAtEdge() {
            var sim = this.mclient.Network.CurrentSim;
            if (sim == null) return;
            Vector3 me = this.mclient.Self.SimPosition;
            var avatars = sim.ObjectsAvatars.Values.Where(av =>
                av.ID != this.mclient.Self.AgentID
                && Vector3.Distance(av.Position, me) <= 20).ToList();
            Vector3 centroid = me;
            if (avatars.Count > 0) {
                centroid = new Vector3(
                    avatars.Average(a => a.Position.X),
                    avatars.Average(a => a.Position.Y),
                    avatars.Average(a => a.Position.Z));
            }
            string[] keywords = { "Chair", "Stool", "Bench", "Sofa" };
            var prims = sim.ObjectsPrimitives.Values.Where(
                prim => prim.ParentID == 0 && prim.Position != Vector3.Zero
                        && Vector3.Distance(prim.Position, me) < 20).ToList();
            this.RequestObjectProperties(prims, 100);
            var candidates = new List<Primitive>();
            var metrics = new List<(float, float)>();
            foreach (var prim in prims) {
                string name = prim.Properties?.Name ?? "";
                if (!Array.Exists(keywords, k =>
                        name.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                candidates.Add(prim);
                metrics.Add((Vector3.Distance(prim.Position, me),
                    Vector3.Distance(prim.Position, centroid)));
            }
            int idx = EventCrowdWatch.ChooseEdgeChair(metrics, 20f);
            if (idx >= 0) {
                // オブジェクト名は外部文字列なのでログに出さない。
                Console.WriteLine("event crowd: sitting on edge chair");
                this.RequestSitAndVerify(candidates[idx].ID, UUID.Zero, 0, "sit_chair");
            } else {
                Console.WriteLine("event crowd: no edge chair, falling back");
                this.sitChair(holdPosture: false);
            }
        }

        void chatModeCommand(UUID fromUUID, string fromName, string message ,int type) {
            string mes = "";
            this.chatModeManualUntil = DateTime.UtcNow.AddHours(1);
            if (message.Contains("指名")) {
                this.chatMode = ChatMode.Nominate;
                mes = "チャットモードを指名モードに変更しました。";
                foreach (var nickname in this.nicknames) {
                    mes += nickname + ",";
                }
                mes += "から始まる言葉のみ反応します。";
            } else if (message.Contains("全レス")) {
                this.chatMode = ChatMode.All;
                mes = "チャットモードを全レスモードに変更しました。うるさい場合は指名モードにしてください。";
            }
            this.mclient.Say(fromUUID, mes, 0, type);
        }
        void whereCommand(UUID fromUUID, string fromName, string message ,int type) {
            string mes = "Sim: " + this.mclient.Network.CurrentSim.ToString() + "' Position: " + this.mclient.Self.SimPosition.ToString();
            Vector3 globalPos = this.getCurrentGlobalPosition();
            mes += "\n" + "グローバル座標:" + globalPos.X + "," + globalPos.Y + "." + globalPos.Z;
            var pos = this.mclient.Self.SimPosition;
            mes += "\nここに来てね: http://maps.secondlife.com/secondlife/"
                + Uri.EscapeDataString(this.mclient.Network.CurrentSim.Name)
                + "/" + (int)pos.X + "/" + (int)pos.Y + "/" + (int)pos.Z;
            this.mclient.Say(fromUUID, mes, 0, type);
        }
        void channelChatCommand(UUID fromUUID, string fromName, string message ,int type) {
            string mes = "";
            int index = message.IndexOf("チャンネルチャット");
            int index2 = message.IndexOf(" ", index);
            if (index2 == -1) {
                mes = "チャンネル番号を指定してください";
                this.mclient.Say(fromUUID, mes, 0, type);
                return;
            }
            int index3 = message.IndexOf(" ", index2+1);
            if (index3 == -1) {
                mes = "押したいボタンを指定してください";
                this.mclient.Say(fromUUID, mes, 0, type);
                return;
            }

            string channel = message.Substring(index2+1, index3 - index2-1); // わからん！スペースで一回配列にしたほうがいいのか？
            string button = message.Substring(index3+1,message.Length - index3-1);
            mes = "チャンネル:" + Int32.Parse(channel).ToString() + ",押したいボタン:" + button;
            this.mclient.Say(fromUUID, mes, 0, type);

            // FIX ME: マイナスチャンネルでの発言が通らない
            this.mclient.Self.Chat(button, Int32.Parse(channel), ChatType.Normal);

            // MEGABOLTの実装
            //this.mclient.Self.ReplyToScriptDialog(ed.Channel, butindex, butlabel, ed.ObjectID);
        }
        void buttonClickCommand(UUID fromUUID, string fromName, string message ,int type) {
            string mes = "";
            int index = message.IndexOf("ボタンクリック");
            int index2 = message.IndexOf(" ", index);
            string arrString = message.Substring(index2+1, message.Length - index2-1);
            string[] arr =  arrString.Split(' ');

            if (arr.Length == 0) {
                mes = "チャンネル番号を指定してください";
            } else if (arr.Length == 1) {
                mes = "インデックスを指定してください";
            } else if (arr.Length == 2) {
                mes = "ボタン名を指定してください";
            } else if (arr.Length == 3) {
                mes = "オブジェクトIDを指定してください";
            }
            if (mes.Length > 0) {
                this.mclient.Say(fromUUID, mes, 0, type);
                return;
            }
            string channel = arr[0];
            string btnIndex = arr[1];
            string btnLabel = arr[2];
            string objectId = arr[3];
            //mes = channel + "," + btnIndex + "," + btnLabel + "," + objectId;
            //this.mclient.Say(fromUUID, mes, 0, type);

            this.mclient.Self.ReplyToScriptDialog(Int32.Parse(channel), Int32.Parse(btnIndex), btnLabel, UUID.Parse(objectId));
        }
        void forwardCommand(UUID fromUUID, string fromName, string message ,int type) {
            movecommand.Forward();
        }
        void backCommand(UUID fromUUID, string fromName, string message ,int type) {
            movecommand.Back();
        }
        void rightCommand(UUID fromUUID, string fromName, string message ,int type) {
            movecommand.Right();
        }
        void leftCommand(UUID fromUUID, string fromName, string message ,int type) {
            movecommand.Left();
        }
        void patrolPauseCommand(UUID fromUUID, string fromName, string message ,int type) {
            if (!IsOwner(fromUUID, fromName)) return;
            this.patrol.Pause();
            this.mclient.Say(fromUUID, "巡回を止めたよ", 0, type);
        }
        void patrolResumeCommand(UUID fromUUID, string fromName, string message ,int type) {
            if (!IsOwner(fromUUID, fromName)) return;
            this.patrol.Resume();
            this.mclient.Say(fromUUID, "巡回を再開するよ", 0, type);
        }
        private bool PostureHeld => DateTime.Now < this.postureHeldUntil;

        private void HoldPosture(string reason) {
            this.loiter = false;
            this.explicitLoiter = false;
            this.loiterTargetPos = null;
            this.mclient.Self.AutoPilotCancel();
            this.postureHeldUntil = DateTime.Now.AddMinutes(30);
            this.postureHoldReason = reason;
            Console.WriteLine("posture: held reason=" + reason);
        }

        private void ReleasePosture(string reason) {
            if (!this.PostureHeld) return;
            this.postureHeldUntil = DateTime.MinValue;
            Console.WriteLine("posture: released reason=" + reason
                + " held=" + this.postureHoldReason);
            this.postureHoldReason = "";
        }

        void loiterCommand(UUID fromUUID, string fromName, string message ,int type) {
            this.ReleasePosture("loiter");
            // 新しいうろうろの開始。前の経路と目標は日別指標上
            // 打ち切り/未到達として閉じる。
            if (this.walkRouteActive)
                this.walkMapRecorder.RecordRouteAbandoned(DateTime.UtcNow);
            this.walkRouteActive = false;
            this.walkRouteWaypoints.Clear();
            this.loiterGoalPos = null;
            //this.findRandomObject();
            //this.targetPrim = this.getNextPrim();
            this.followTargetId = UUID.Zero;
            this.loiterStartRegionPos = this.mclient.Self.SimPosition;
            // 新しいうろうろでは前回の引っかかり方向の記憶を持ち越さない。
            this.loiterAvoidance.Clear();
            this.loiterStuckAttempt = 0;
            this.loiterNearTarget = false;
            this.walkRouteWaypoints.Clear();
            this.loiter = true;
            // 自律行動はUUID.Zeroで呼ぶ。相手に頼まれた場合だけ
            // 明示依頼として会話中ガードを素通りし、すぐ立つ。
            this.explicitLoiter = fromUUID != UUID.Zero;
            if (this.explicitLoiter) {
                Console.WriteLine("loiter: explicit request, bypassing in-conversation guard");
                this.standupcommand.setCurrentAnims(this.currentAnims);
                this.standupcommand.Execute(fromUUID, fromName, "", type);
                // 次のタイマーで移動を始める (LOITER_TIMER待ちにしない)。
                this.lastLoiterDateTime = DateTime.Now.AddSeconds(-Constants.LOITER_TIMER - 1);
            }
        }
        void randomCommand(UUID fromUUID, string fromName, string message ,int type) {
            string mes = "";
            string arg = message.ToLower();
            if (arg.Contains("on")) {
                this.randomChat = true;
                mes = "ランダム発言をONにしました。邪魔なときな「" + this.nicknames[0] + "ランダム発言 OFF」と命令してください。";
            } else if (arg.Contains("off")) {
                this.randomChat = false;
                mes = "ランダム発言をOFFにしました。寂しいときな「" + this.nicknames[0] + "ランダム発言 ON」と命令してください。";
            }
            this.mclient.Say(fromUUID, mes, 0, type);
        }
        void animListCommand(UUID fromUUID, string fromName, string message ,int type) {
            animationcommand.list(fromUUID, fromName, message, type);
        }
        void animCommand(UUID fromUUID, string fromName, string message ,int type) {
            var arr1 = message.Split(' ');
            if (arr1.Length == 1) {
                string mes = "アニメーション名を指定してください";
                this.mclient.Say(fromUUID, mes, 0, type);
                return;
            }
            string animName = arr1[arr1.Length-1];
            animationcommand.play(animName);
        }
        void danceCommand(UUID fromUUID, string fromName, string message ,int type) {
            //Random r = new System.Random();
            //int next = r.Next(1, 7);
            //string danceanim = "DANCE" + next.ToString();
            //animationcommand.play(danceanim);
            this.ReleasePosture("dance");
            this.randomDance();
        }
        // ダンスパッドに座ってみんなと踊る (一人で踊る danceCommand とは別)。
        // 近くのオブジェクトから名前でパッドを探して座る。見つからない場合は
        // 周囲のオブジェクト名をログに残す (実データで正式名称を確定するため)。
        void sitDancePad(bool holdPosture = true, UUID fromUUID = default,
                int type = 0) {
            this.sitNearbyObject(new[] { "Dance" }, "dance pad", holdPosture,
                fromUUID, type);
        }
        // 近くの椅子に座る (ダンスパッドとは別)。
        void sitChair(bool holdPosture = true, UUID fromUUID = default,
                int type = 0) {
            this.sitNearbyObject(new[] { "Chair", "Stool", "Bench", "Sofa" },
                "chair", holdPosture, fromUUID, type);
        }
        void sitNearbyObject(string[] keywords, string label,
                bool holdPosture = true, UUID fromUUID = default, int type = 0) {
            Vector3 location = this.mclient.Self.SimPosition;
            var prims = this.mclient.Network.CurrentSim.ObjectsPrimitives.Values.Where(
                prim => prim.ParentID == 0 && prim.Position != Vector3.Zero
                        && Vector3.Distance(prim.Position, location) < 15).ToList();
            this.RequestObjectProperties(prims, 100);
            Primitive? pad = null;
            float best = float.MaxValue;
            foreach (var prim in prims) {
                string name = prim.Properties?.Name ?? "";
                float dist = Vector3.Distance(prim.Position, location);
                if (Array.Exists(keywords, k => name.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) && dist < best) {
                    pad = prim; best = dist;
                }
            }
            if (pad != null) {
                // オブジェクト名は外部文字列なのでログに出さない。
                Console.WriteLine("sit " + label + ": found distBand="
                    + (best <= 2 ? "very-close" : best <= 5 ? "close"
                        : best <= 10 ? "a-little-away" : "far"));
                this.RequestSitAndVerify(pad.ID, fromUUID, type,
                    label == "chair" ? "sit_chair" : "sit_pad");
                if (holdPosture) this.HoldPosture(label == "chair" ? "sit_chair" : "sit_pad");
            } else {
                Console.WriteLine("sit " + label + ": not found nearby");
                if (fromUUID != UUID.Zero) {
                    this.mclient.Say(fromUUID,
                        "ごめん、近くに座れそうなものが見つからなかったよ。",
                        0, type);
                }
            }
        }

        // 座る要求を出し、実際にその対象へ座れたかを状態変化で確認する。
        // 固定時間で成否を断定せず、着席状態 (SittingOn / 自分のアバターの
        // 親プリム) が対象プリムと同一・親子・同一リンクセットの関係に
        // なるまで観察する。実地事例 (2026-12-28) では実際に座れているのに
        // LocalID 一致だけの判定で10秒後に失敗文が出たため、関係判定は
        // SitVerify に切り出し、観察窓も30秒まで延ばした。観察窓を過ぎても
        // 対象リンクセットに座れていない場合だけ失敗文を送る。対象が
        // シム内に見つからず判定できない場合は失敗と断言しない。
        // 診断ログには成否・関係種別・経過だけを出し、UUID・名前・
        // 座標は出さない。
        void RequestSitAndVerify(UUID target, UUID fromUUID, int type,
                string label) {
            var sim = this.mclient.Network.CurrentSim;
            uint targetLocalId = sim?.ObjectsPrimitives.Values
                .FirstOrDefault(prim => prim.ID == target)?.LocalID ?? 0;
            this.mclient.Self.RequestSit(target, Vector3.Zero);
            this.mclient.Self.Sit();
            _ = Task.Run(async () => {
                var stopwatch = System.Diagnostics.Stopwatch.StartNew();
                try {
                    if (targetLocalId == 0) {
                        Console.WriteLine("intent: sit-verify kind=" + label
                            + " result=unknown reason=target-not-in-sim"
                            + " relation=" + SitVerify.None);
                        return;
                    }
                    string relation = SitVerify.None;
                    while (stopwatch.Elapsed < TimeSpan.FromSeconds(30)) {
                        var current = this.mclient.Network.CurrentSim;
                        var selfAvatar = current?.ObjectsAvatars.Values
                            .FirstOrDefault(a => a.ID == this.mclient.Self.AgentID);
                        uint seatedLocalId = this.mclient.Self.SittingOn != 0
                            ? this.mclient.Self.SittingOn
                            : selfAvatar?.ParentID ?? 0;
                        var parentByLocalId = current == null
                            ? new Dictionary<uint, uint>()
                            : current.ObjectsPrimitives.Values
                                .GroupBy(prim => prim.LocalID)
                                .ToDictionary(g => g.Key,
                                    g => g.First().ParentID);
                        relation = SitVerify.Relation(targetLocalId,
                            seatedLocalId, parentByLocalId);
                        if (SitVerify.IsSeatedOnTarget(relation)) {
                            Console.WriteLine("intent: sit-verify kind=" + label
                                + " result=seated relation=" + relation
                                + " elapsedMs=" + stopwatch.ElapsedMilliseconds);
                            return;
                        }
                        await Task.Delay(250);
                    }
                    Console.WriteLine("intent: sit-verify kind=" + label
                        + " result=not-seated relation=" + relation
                        + " elapsedMs=" + stopwatch.ElapsedMilliseconds);
                    if (fromUUID != UUID.Zero) {
                        this.mclient.Say(fromUUID,
                            "ごめん、うまく座れなかったよ。", 0, type);
                    }
                } catch (Exception ex) {
                    Console.WriteLine("intent: sit-verify kind=" + label
                        + " result=unknown reason=error-" + ex.GetType().Name);
                }
            });
        }
        async void secondLifeCommand(UUID fromUUID, string fromName, string message ,int type) {
            this.mclient.Say(fromUUID, await SecondLifeFeedCommand.feed(), 0, type);
        }
        void itemListCommand(UUID fromUUID, string fromName, string message ,int type) {
            UUID folderUUID = UUID.Zero;
            List<InventoryBase> contents = this.mclient.Inventory.Store.GetContents(this.mclient.Inventory.Store.RootFolder.UUID);
            if (contents != null) {
                foreach (InventoryBase i in contents) {
                    if (i.Name == "Objects") {
                        folderUUID = i.UUID;
                        break;
                    }
                    //if (i is InventoryFolder folder) {
                    //    // TODO: Nest
                    //}
                }
            } else {
                Console.WriteLine("Objects folder not found");
                return;
            }

            InventoryFolder folder = (InventoryFolder)this.mclient.Inventory.Store[folderUUID];
            List<InventoryItem> items = new List<InventoryItem>();
            contents =  this.FolderContentsSync(folderUUID);
            if (contents == null) {
                Console.WriteLine("Failed to get contents of " + "Objects");
                return;
            }
            string mes = "";
            foreach (InventoryBase item in contents)
            {
                mes += item.Name + ",\n";
            }
            this.mclient.Say(fromUUID, mes, 0, type);
        }
        // フォルダ内容を同期取得する (旧 FolderContents の代替、20秒タイムアウト)
        private List<InventoryBase> FolderContentsSync(UUID folderUUID) {
            try {
                using var cts = new System.Threading.CancellationTokenSource(System.TimeSpan.FromSeconds(20));
                return this.mclient.Inventory.FolderContentsAsync(folderUUID, this.mclient.Self.AgentID,
                    true, true, InventorySortOrder.ByName, cts.Token).GetAwaiter().GetResult();
            } catch (Exception ex) {
                Console.WriteLine("FolderContentsSync: " + ex.Message);
                return null;
            }
        }
        void attachCommand(UUID fromUUID, string fromName, string message ,int type) {
            var arr1 = message.Split(' ');
            if (arr1.Length == 1) {
                string mes = "アイテム名称を指定してください";
                this.mclient.Say(fromUUID, mes, 0, type);
                return;
            }
            string itemName = arr1[arr1.Length-1];
            Console.WriteLine(itemName);

            UUID folderUUID = UUID.Zero;
            List<InventoryBase> contents = this.mclient.Inventory.Store.GetContents(this.mclient.Inventory.Store.RootFolder.UUID);
            if (contents != null) {
                foreach (InventoryBase i in contents) {
                    if (i.Name == "Objects") {
                        folderUUID = i.UUID;
                        break;
                    }
                    //if (i is InventoryFolder folder) {
                    //    // TODO: Nest
                    //}
                }
            } else {
                Console.WriteLine("Objects folder not found");
                return;
            }

            //UUID folderUUID = new UUID("d5131324-0362-4556-992e-65a912d515dd"); // Objects
            InventoryFolder folder = (InventoryFolder)this.mclient.Inventory.Store[folderUUID];
            //UUID itemUUid = new UUID("0ba3cfeb-7417-7be4-0df9-1288625d5470"); // Fairy Wings I SUPPORT UKRAINE v11
            ////FIX ME: item null
            //InventoryItem item = this.mclient.Inventory.FetchItem(itemUUid, this.mclient.Self.AgentID, 1000);
            //if (item == null) {
            //    Console.WriteLine("attach item is null");
            //    return;
            //}
            ////InventoryItem item = (InventoryItem)this.mclient.Inventory.Store[itemUUid];
            /*List<InventoryBase> */contents =  this.FolderContentsSync(folderUUID);
            List<InventoryItem> items = new List<InventoryItem>();
            if (contents == null) {
                Console.WriteLine("Failed to get contents of " + "Objects");
                return;
            }
            foreach (InventoryBase item in contents)
            {
                if (item is InventoryItem inventoryItem) {
                    items.Add(inventoryItem);
                    if (inventoryItem.Name.Contains(itemName)) {
                        this.mclient.Appearance.Attach(inventoryItem, AttachmentPoint.Default);
                        Console.WriteLine(inventoryItem.Name + "," + inventoryItem.UUID.ToString());
                        break;
                    }
                }
            }
        }
        void detachCommand(UUID fromUUID, string fromName, string message ,int type) {
            var arr1 = message.Split(' ');
            if (arr1.Length == 1) {
                string mes = "アイテム名称を指定してください";
                this.mclient.Say(fromUUID, mes, 0, type);
                return;
            }
            string itemName = arr1[arr1.Length-1];
            Console.WriteLine(itemName);

            UUID folderUUID = UUID.Zero;
            List<InventoryBase> contents = this.mclient.Inventory.Store.GetContents(this.mclient.Inventory.Store.RootFolder.UUID);
            if (contents != null) {
                foreach (InventoryBase i in contents) {
                    if (i.Name == "Objects") {
                        folderUUID = i.UUID;
                        break;
                    }
                    //if (i is InventoryFolder folder) {
                    //    // TODO: Nest
                    //}
                }
            } else {
                Console.WriteLine("Objects folder not found");
                return;
            }
            //UUID folderUUID = new UUID("d5131324-0362-4556-992e-65a912d515dd"); // Objects
            InventoryFolder folder = (InventoryFolder)this.mclient.Inventory.Store[folderUUID];
            //UUID itemUUid = new UUID("0ba3cfeb-7417-7be4-0df9-1288625d5470"); // Fairy Wings I SUPPORT UKRAINE v11
            ////FIX ME: item null
            //InventoryItem item = this.mclient.Inventory.FetchItem(itemUUid, this.mclient.Self.AgentID, 1000);
            ////InventoryItem item = (InventoryItem)this.mclient.Inventory.Store[itemUUid];
            //if (item == null) {
            //    Console.WriteLine("detach item is null");
            //    return;
            //}
            /*List<InventoryBase> */contents =  this.FolderContentsSync(folderUUID);
            List<InventoryItem> items = new List<InventoryItem>();
            if (contents == null) {
                Console.WriteLine("Failed to get contents of " + "Objects");
                return;
            }
            foreach (InventoryBase item in contents)
            {
                if (item is InventoryItem inventoryItem) {
                    items.Add(inventoryItem);
                    if (inventoryItem.Name.Contains(itemName)) {
                        this.mclient.Appearance.Detach(inventoryItem);
                        Console.WriteLine(inventoryItem.Name + "," + inventoryItem.UUID.ToString());
                        break;
                    }
                }
            }
        }
        void inventoryCommand(UUID fromUUID, string fromName, string message ,int type) {
            this.inventorylistcommand.Execute(fromUUID, fromName, message, type);
        }
        void appearanceCommand(UUID fromUUID, string fromName, string message ,int type) {
            // CAUTION: 現在実装が不完全です

            //string[] args = new String[]{"Clothing/kani"}; // Clothing/kani
            //string appearance = args.Aggregate(string.Empty, (current, t) => current + (t + " "));
            //appearance = appearance.TrimEnd();
            //// FIX ME: フォルダが見つけられない
            //UUID folder = this.mclient.Inventory.FindObjectByPath(this.mclient.Inventory.Store.RootFolder.UUID, this.mclient.Self.AgentID, appearance, 20 * 1000);
            //if (folder == UUID.Zero) {
            //    Console.WriteLine("Outfit path " + appearance + " not found");
            //    return;
            //}

            // ERROR - Failed to fetch the current agent wearables, cannot safely replace outfit
            // AppearanceManager.cs if (needsCurrentWearables && !GetAgentWearables())
            // kani 0b329337-02d8-0aad-4202-ece611bf500e
            // nuko ef676e23-ea67-0abb-6e67-03e9d499e43a
            UUID folderUUID = new UUID("0b329337-02d8-0aad-4202-ece611bf500e");
            InventoryFolder folder = (InventoryFolder)this.mclient.Inventory.Store[folderUUID];
            List<InventoryBase> contents =  this.FolderContentsSync(folderUUID);
            List<InventoryItem> items = new List<InventoryItem>();
            if (contents == null) {
                Console.WriteLine("Failed to get contents of " + "nuko");
                return;
            }
            foreach (InventoryBase item in contents)
            {
                if (item is InventoryItem inventoryItem)
                    items.Add(inventoryItem);
            }
            var lockSlim = new ReaderWriterLockSlim(LockRecursionPolicy.SupportsRecursion);
            lockSlim.EnterWriteLock();
            this.mclient.Appearance.ReplaceOutfitAsync(items, false).GetAwaiter().GetResult();
            lockSlim.ExitWriteLock();
            this.mclient.Appearance.RequestSetAppearance(true);
        }
        void shootCommand(UUID fromUUID, string fromName, string message ,int type) {
            this.mclient.Self.Movement.Mouselook = true;
            this.mclient.Self.Movement.MLButtonDown = true;
            this.mclient.Self.Movement.SendUpdate();

            this.mclient.Self.Movement.MLButtonUp = true;
            this.mclient.Self.Movement.MLButtonDown = false;
            this.mclient.Self.Movement.FinishAnim = true;
            this.mclient.Self.Movement.SendUpdate();

            this.mclient.Self.Movement.Mouselook = false;
            this.mclient.Self.Movement.MLButtonUp = false;
            this.mclient.Self.Movement.FinishAnim = false;
            this.mclient.Self.Movement.SendUpdate();
        }
        void versionCommand(UUID fromUUID, string fromName, string message ,int type) {
            this.mclient.Say(fromUUID,
                this.lang.Format("reply.version", this.firstPerson, AppVersion.Version,
                    this.botData.CurrentDataVersion), 0, type);
        }
        void debugCommand(UUID fromUUID, string fromName, string message ,int type) {
            this.randomDance();
        }
#endregion
        private void randomDance() {
            this.danceDic = this.botData.LoadDances();
            if (this.danceDic.Count == 0) {
                Console.WriteLine("dance: dances.json is empty, skipping");
                return;
            }
            UUID dir = getInventoryUUID("#LittlePierceDanceSet", this.mclient.Inventory.Store.RootFolder.UUID);
            if (dir != UUID.Zero) {
                int count = this.danceDic.Count();
                Random r = new System.Random();
                int danceNum = r.Next(0, count-1);
                string key = this.danceDic.Keys.ToList()[danceNum];
                List<string> nthValue = this.danceDic[key];
                string danceName = nthValue[0];
                string danceCommand = nthValue[1];
                int danceTime = Int32.Parse(nthValue[2]);
                Console.WriteLine("DanceName:" + danceName + ",DanceCommand:" + danceCommand + ",DanceTime:" + danceTime.ToString());

                this.dancing = true;
                Console.WriteLine("attach dir->" + dir.ToString());
                attach(dir, danceName);
                Thread.Sleep(1000 * 10);
                this.mclient.Say(UUID.Zero, "聞いてください、" + key, 0, 0);
                this.mclient.Say(UUID.Zero, danceCommand, 0, 0);
                Thread.Sleep(danceTime);
                detach(dir, danceName);
                standupcommand.setCurrentAnims(this.currentAnims);
                standupcommand.Execute(UUID.Zero, "", "", 0);
                this.dancing = false;
            }
        }

        private void stopDance() {
            UUID dir = getInventoryUUID("#LittlePierceDanceSet", this.mclient.Inventory.Store.RootFolder.UUID);
            if (dir != UUID.Zero) {
                allDetach(dir);
            }
        }

        private Primitive? getNextPrim() {
            if (this.MovementTargetPrims == null) return null;
            int primsCount = MovementTargetPrims.Count;
            Random r = new System.Random();
            int next = r.Next(0, primsCount);
            int i=0;
            foreach (Primitive p in MovementTargetPrims)
            {
                if (i == next) {
                    //target
                    Console.WriteLine(p.Properties.Name);
                    return p;
                }
                i++;
            }
            return null;
        }

        void Self_AnimationsChanged(object? sender, AnimationsChangedEventArgs e) {
            var anims = e.Animations;
            //Console.WriteLine(anims.Count);

            // get current Animations UUID
            this.currentAnims.Clear();
            foreach (UUID anim in anims.Keys) {
                this.currentAnims.Add(anim);
            }
        }
        // 自分から話しかける (改善案7番)。既定オフ、greet.json の
        // mode=shadow で診断ログだけ、mode=on で公開チャットに短く一言。
        // サンドボックス・混雑・会話中・ダンス中・追従中・姿勢保持中は
        // 全体抑制し、座っている相手・高さの違う相手には声をかけない。
        private void CheckProactiveGreet(bool placeAllowsRandom) {
            var config = this.greetConfig.Current;
            if (config.Mode == GreetMode.Off) return;
            DateTime now = DateTime.Now;
            if (now - this.lastGreetCheckAt < TimeSpan.FromSeconds(5)) return;
            this.lastGreetCheckAt = now;
            var sim = this.mclient.Network.CurrentSim;
            if (!this.mclient.Network.Connected || sim == null) return;
            string? blocked = null;
            if (!placeAllowsRandom) blocked = "place";
            else if (this.quietMode) blocked = "quiet";
            else if ((now - this.lastIncomingChatDateTime).TotalMinutes < 5) blocked = "in-conversation";
            else if (this.dancing) blocked = "dancing";
            else if (this.followTargetId != UUID.Zero) blocked = "following";
            else if (this.PostureHeld) blocked = "posture-held";
            Vector3 me = this.mclient.Self.SimPosition;
            var candidates = new List<GreetCandidate>();
            foreach (var av in sim.ObjectsAvatars.Values) {
                if (av.ID == this.mclient.Self.AgentID) continue;
                if (OwnerIdentity.Matches(av.ID, av.Name, this.owner, this.ownerUuid)) continue;
                double distance = Vector3.Distance(av.Position, me);
                if (distance > config.DistanceMeters * 1.5) continue;
                bool known = this.sharedFriends.IsFriend(av.ID)
                    || this.mclient.Friends.FriendList.ContainsKey(av.ID)
                    || File.Exists(System.IO.Path.Combine(
                        this.botData.MemoryDirectory, av.ID.ToString() + ".json"));
                candidates.Add(new GreetCandidate(av.ID, distance,
                    Math.Abs(av.Position.Z - me.Z), known, av.ParentID != 0));
            }
            var decision = this.greetTracker.Update(
                now, candidates, config, blocked, this.greetHistory);
            string? stats = this.greetTracker.StatsDiagnostic(now);
            if (stats != null) Console.WriteLine(stats);
            if (decision == null) return;
            var (candidate, stay) = decision.Value;
            string kind = candidate.Known ? "known" : "new";
            string distanceBand = candidate.Distance < 5 ? "<5m"
                : candidate.Distance < 10 ? "5-10m" : "10m+";
            // 影モードでも記録を付け、頻度判定が本番と同じになるようにする。
            this.greetHistory.Record(candidate.Id, now);
            this.greetTracker.Forget(candidate.Id);
            if (config.Mode == GreetMode.Shadow) {
                Console.WriteLine("greet: shadow would-greet kind=" + kind
                    + " distance=" + distanceBand
                    + " stay=" + (int)stay + "s");
                return;
            }
            string language = this.lang.Language;
            string mes = GreetPhrases.Pick(this.lang, language, this.behaviorRandom);
            if (this.mclient.galMojiMode) mes = this.mclient.GetGalMoji(mes);
            this.mclient.Say(candidate.Id, mes, 0, 0);
            this.lastChatDateTime = now;
            Console.WriteLine("greet: greeted kind=" + kind
                + " distance=" + distanceBand + " stay=" + (int)stay + "s");
        }
        // 歩ける場所の地図 (issue #208 段階2+3)。記録するのは
        // うろうろ歩行中だけ。座位・飛行・追従・ダンス中は理由付きで
        // 見送り、診断ログの件数にだけ残す。mode=on のときだけ
        // 道選び (目標選びと中継点) にも使う。
        private void CheckWalkMap() {
            var config = this.walkMapConfig.Current;
            var sim = this.mclient.Network.CurrentSim;
            WalkMapObservation? observation = null;
            if (sim != null) {
                Vector3 pos = this.mclient.Self.SimPosition;
                string? skipReason = null;
                if (!this.mclient.Network.Connected) skipReason = "disconnected";
                else if (!this.loiter) skipReason = "not-loiter";
                else if (this.dancing) skipReason = "dancing";
                else if (this.followTargetId != UUID.Zero) skipReason = "following";
                else if (this.mclient.Self.SittingOn != 0) skipReason = "sitting";
                else if (this.mclient.Self.Movement.Fly) skipReason = "flying";
                else if (pos == Vector3.Zero) skipReason = "position";
                observation = new WalkMapObservation(
                    sim.Name, pos.X, pos.Y, pos.Z,
                    skipReason == null, skipReason,
                    this.loiterTargetPos?.X, this.loiterTargetPos?.Y,
                    this.loiterStartRegionPos.X, this.loiterStartRegionPos.Y,
                    this.loiterStartRegionPos.Z);
                // 日別指標の到達判定: 最終目標へ水平2m以内。
                // 中断 (座位・飛行・追従・ダンス・切断等) や
                // mode=off では未到達のまま閉じる。
                if (this.loiterGoalPos.HasValue) {
                    if (skipReason != null
                            || config.Mode == WalkMapMode.Off) {
                        this.loiterGoalPos = null;
                    } else {
                        double goalDx = this.loiterGoalPos.Value.X - pos.X;
                        double goalDy = this.loiterGoalPos.Value.Y - pos.Y;
                        if (Math.Sqrt(goalDx * goalDx + goalDy * goalDy)
                                <= 2.0) {
                            this.walkMapRecorder.RecordLoiterReached(
                                DateTime.UtcNow, config.Mode);
                            this.loiterGoalPos = null;
                            // 最終中継点まで発行済みなら経路完了。
                            if (this.walkRouteActive
                                    && this.walkRouteWaypoints.Count == 0) {
                                this.walkMapRecorder.RecordRouteCompleted(
                                    DateTime.UtcNow);
                                this.walkRouteActive = false;
                            }
                        }
                    }
                }
            }
            var rolePlaces = this.patrol.PlacesForWalkMap()
                .Select(place => new WalkMapRolePlace(
                    WalkMapRoleLabel(place), place.Sim,
                    place.X, place.Y, place.Z))
                .ToList();
            this.walkMapRecorder.Tick(DateTime.UtcNow, config,
                observation, rolePlaces);
        }

        // 段階3: 中継点への到達を見て次の中継点をAutoPilotへ渡す。
        // 1秒タイマーから呼ばれる。うろうろが止まる条件では経路を
        // 捨てる (座位・追従・ダンス・巡回テレポートを跨がない)。
        // ログは件数だけ (座標・リージョン名なし)。
        private void AdvanceWalkRoute() {
            // 最終中継点の発行後 (キュー空) も完了/打ち切りが
            // 決まるまで見る。
            if (this.walkRouteWaypoints.Count == 0
                    && !this.walkRouteActive) return;
            if (!this.loiter || this.dancing
                    || this.followTargetId != UUID.Zero
                    || this.mclient.Self.SittingOn != 0
                    || this.mclient.Self.Movement.Fly
                    || !this.mclient.Network.Connected
                    || this.mclient.Network.CurrentSim == null
                    || this.walkMapConfig.Current.Mode != WalkMapMode.On) {
                if (this.walkRouteActive)
                    this.walkMapRecorder.RecordRouteAbandoned(
                        DateTime.UtcNow);
                this.walkRouteActive = false;
                this.walkRouteWaypoints.Clear();
                this.loiterGoalPos = null;
                return;
            }
            if (!this.loiterTargetPos.HasValue) {
                if (this.walkRouteActive)
                    this.walkMapRecorder.RecordRouteAbandoned(
                        DateTime.UtcNow);
                this.walkRouteActive = false;
                this.walkRouteWaypoints.Clear();
                this.loiterGoalPos = null;
                return;
            }
            // 会話中は中継点を進めない (明示うろうろは除く)。
            // 一時停止の間はタイムアウトも進めない。
            if (!this.explicitLoiter
                    && (DateTime.Now - this.lastIncomingChatDateTime)
                        .TotalMinutes < 5) {
                this.walkRouteWaypointSince = DateTime.UtcNow;
                return;
            }
            Vector3 nowPos = this.mclient.Self.SimPosition;
            Vector3 waypoint = this.loiterTargetPos.Value;
            double distance = Math.Sqrt(
                Math.Pow(waypoint.X - nowPos.X, 2)
                + Math.Pow(waypoint.Y - nowPos.Y, 2));
            bool timedOut = (DateTime.UtcNow - this.walkRouteWaypointSince)
                > TimeSpan.FromSeconds(30);
            if (this.walkRouteWaypoints.Count == 0) {
                // 最終中継点へ向かっている。水平2m以内で経路完了
                // (到達の記録は CheckWalkMap 側が先に行う場合が
                // 多い。ここはその取りこぼし用の受け皿)。
                if (distance <= 2.0) {
                    this.walkMapRecorder.RecordRouteCompleted(
                        DateTime.UtcNow);
                    this.walkRouteActive = false;
                    return;
                }
                if (!timedOut) return;
                Console.WriteLine("walkmap route: abandoned reason=timeout"
                    + " remaining=0");
                this.walkMapRecorder.RecordRouteAbandoned(DateTime.UtcNow);
                this.walkRouteActive = false;
                this.loiterGoalPos = null;
                this.loiterTargetPos = null;
                this.mclient.Self.AutoPilotCancel();
                return;
            }
            if (distance > 1.6 && !timedOut) return;
            if (timedOut && distance > 1.6) {
                // 中継点へ届かないまま時間が過ぎたら経路を捨て、
                // 次のうろうろ行動で選び直す (押し込み続けない)。
                Console.WriteLine("walkmap route: abandoned reason=timeout"
                    + " remaining=" + this.walkRouteWaypoints.Count);
                this.walkMapRecorder.RecordRouteAbandoned(DateTime.UtcNow);
                this.walkRouteActive = false;
                this.loiterGoalPos = null;
                this.walkRouteWaypoints.Clear();
                this.loiterTargetPos = null;
                this.mclient.Self.AutoPilotCancel();
                return;
            }
            Vector3 next = this.walkRouteWaypoints.Dequeue();
            this.IssueLoiterMove(next);
            if (this.walkRouteWaypoints.Count == 0)
                Console.WriteLine("walkmap route: final waypoint issued");
        }

        // うろうろ移動を1つ発行する。目標と開始位置を記録し、
        // 引っかかり検知と地図の失敗記録がこの目標で働くようにする。
        private void IssueLoiterMove(Vector3 target) {
            var sim = this.mclient.Network.CurrentSim;
            if (sim == null) return;
            this.mclient.Self.Movement.TurnToward(target);
            this.mclient.Self.Movement.SendUpdate(false);
            uint regionX, regionY;
            Utils.LongToUInts(sim.Handle, out regionX, out regionY);
            this.mclient.Self.AutoPilot(target.X + regionX,
                target.Y + regionY, target.Z - 2f);
            this.loiterTargetPos = target;
            this.loiterMoveStartPos = this.mclient.Self.SimPosition;
            this.walkRouteWaypointSince = DateTime.UtcNow;
        }

        // 集計スナップショットの役割名。場所の正式名やリージョン名は
        // 使わず、種別と時間帯だけから付ける (issue #208)。
        private static string WalkMapRoleLabel(PatrolPlace place) {
            if (string.Equals(place.Kind, "sandbox",
                    StringComparison.OrdinalIgnoreCase))
                return "巡回地点（サンドボックス）";
            if (TimeSpan.TryParse(place.From, out var from)
                    && (from.Hours >= 18 || from.Hours < 5))
                return "巡回地点（夜）";
            return "巡回地点";
        }

        private void updateTimer_Elapsed(object? sender, System.Timers.ElapsedEventArgs e) {
            // 頼まれた状態の変化を30秒ごとに保存する (issue #213)。
            if ((DateTime.Now - this.lastRuntimeStateCheck)
                    .TotalSeconds >= 30) {
                this.lastRuntimeStateCheck = DateTime.Now;
                try { this.PersistRuntimeState(); } catch { }
            }
            if (this.idletalkcommand != null) {
                if (this.idletalkcommand.LastChatAt > this.lastChatDateTime) this.lastChatDateTime = this.idletalkcommand.LastChatAt;
                if (this.idletalkcommand.LastIncomingAt > this.lastIncomingChatDateTime) this.lastIncomingChatDateTime = this.idletalkcommand.LastIncomingAt;
            }
            //foreach (Command c in Commands.Values)
            //    if (c.Active)
            //        c.Think();
            try {
                // 内部で10分間隔に間引かれる。警告はジャーナルと
                // ログファイルの両方に残して朝夜の報告で気づけるようにする。
                string? memoryWarning = this.memoryWatch.Check(DateTime.UtcNow);
                if (memoryWarning != null) {
                    Console.WriteLine("memory warning: " + memoryWarning);
                    this.logger.Warn("memory: " + memoryWarning);
                }
            } catch (Exception ex) {
                Console.WriteLine("memory watch: " + ex.Message);
            }
            try {
                // 内部で1時間間隔に間引かれる（起動直後に1回測る）。
                // 警告はジャーナルとログファイルの両方に残す。
                string? diskWarning = this.diskWatch.Check(DateTime.UtcNow);
                if (diskWarning != null) {
                    Console.WriteLine("disk warning: " + diskWarning);
                    this.logger.Warn("disk: " + diskWarning);
                }
            } catch (Exception ex) {
                Console.WriteLine("disk watch: " + ex.Message);
            }
            try {
                // 内部で観測1.5秒・保存/集計3分・診断30分に間引かれる。
                this.CheckWalkMap();
                this.AdvanceWalkRoute();
            } catch (Exception ex) {
                Console.WriteLine("walkmap: " + ex.GetType().Name);
            }
            this.follow();
            try {
                bool inConversation = (DateTime.Now - this.lastIncomingChatDateTime).TotalMinutes < 5
                    || this.dancing || this.followTargetId != UUID.Zero;
                string currentSim = this.mclient.Network.CurrentSim != null
                    ? this.mclient.Network.CurrentSim.Name : "";
                Vector3 currentPos = this.mclient.Self.SimPosition;
                var patrolTarget = this.mclient.Network.Connected
                    ? this.patrol.Check(inConversation, currentSim,
                        currentPos.X, currentPos.Y, currentPos.Z) : null;
                if (patrolTarget != null) {
                    this.loiter = false;
                    this.explicitLoiter = false;
                    standupcommand.setCurrentAnims(this.currentAnims);
                    standupcommand.Execute(UUID.Zero, "", "", 0);
                    bool ok = this.mclient.Self.TeleportAsync(patrolTarget.Sim,
                        new Vector3(patrolTarget.X, patrolTarget.Y, patrolTarget.Z), new System.Threading.CancellationTokenSource(System.TimeSpan.FromSeconds(60)).Token).GetAwaiter().GetResult();
                    if (!ok) Console.WriteLine("patrol: " + this.mclient.Self.TeleportMessage);
                    this.patrol.ReportResult(patrolTarget, ok);
                }
            } catch (Exception ex) {
                Console.WriteLine("patrol: " + ex.Message);
            }
            try {
                this.CheckStuck();
            } catch (Exception ex) {
                Console.WriteLine("stuck watchdog: " + ex.Message);
            }
            try {
                // 誕生日・レズデイの自分からIMでのお祝い (内部で10分間隔)。
                this.idletalkcommand?.CheckProactiveCelebrations();
                // BOT単独のSNS投稿の下書き (内部で10分間隔、1日1回まで)。
                this.idletalkcommand?.CheckSocialDraft();
            } catch (Exception ex) {
                Console.WriteLine("proactive celebration: " + ex.Message);
            }
            try {
                this.AutoChatMode();
                this.CheckEventCrowd();
                this.CheckProfile();
                this.AutonomousBehavior();
            } catch (Exception ex) {
                Console.WriteLine("behavior: " + ex.Message);
            }
            var currentPlace = this.patrol.CurrentPlace();
            bool placeAllowsRandom = currentPlace == null
                || (currentPlace.AllowRandomChat
                    && !string.Equals(currentPlace.Kind, "sandbox", StringComparison.OrdinalIgnoreCase));
            // 会話が途切れたら軽く話題を振る (公開チャットで話していた相手が
            // まだ10m以内にいて、周りも静かなときだけ1回)。
            // 混雑・サンドボックス・ランダム発言OFF・ダンス中・追従中は振らない。
            try {
                bool nudgeBlocked = !this.randomChat || this.quietMode
                    || this.eventCrowdActive
                    || !placeAllowsRandom || this.dancing || this.followTargetId != UUID.Zero
                    || !this.mclient.Network.Connected;
                bool partnerNearby = false;
                UUID nudgePartner = this.idletalkcommand.TopicNudgePartner;
                var sim = this.mclient.Network.CurrentSim;
                if (!nudgeBlocked && nudgePartner != UUID.Zero && sim != null) {
                    var partnerAvatar = sim.ObjectsAvatars.Values
                        .FirstOrDefault(av => av.ID == nudgePartner);
                    partnerNearby = partnerAvatar != null
                        && Vector3.Distance(partnerAvatar.Position,
                            this.mclient.Self.SimPosition) <= 10f;
                }
                if (this.idletalkcommand.TryTopicNudge(
                        this.lastPublicChatDateTime, partnerNearby, nudgeBlocked)) {
                    // 直後にランダム発言を連投しない。
                    this.lastChatDateTime = DateTime.Now;
                }
            } catch (Exception ex) {
                Console.WriteLine("topic nudge: " + ex.Message);
            }
            try {
                this.CheckProactiveGreet(placeAllowsRandom);
            } catch (Exception ex) {
                Console.WriteLine("greet: " + ex.Message);
            }
            if (this.randomChat && !this.quietMode && placeAllowsRandom
                    && !this.eventCrowdActive) {
                TimeSpan d = DateTime.Now - this.lastChatDateTime;
                if (d.TotalSeconds > Constants.RANDOM_CHAT_TIMER
                        && !RandomSpeechPicker.IsQuiet(DateTime.Now,
                            this.lastPublicChatDateTime,
                            TimeSpan.FromSeconds(Constants.RANDOM_CHAT_QUIET_SECONDS))) {
                    // 周りで会話が続いている間は割り込まない。
                    // タイマーはリセットせず、静かになったら流す。
                    // 理由は1分に1回まで診断ログに残す。
                    if ((DateTime.Now - this.lastRandomSkipLog).TotalMinutes >= 1) {
                        this.lastRandomSkipLog = DateTime.Now;
                        Console.WriteLine("random speech: skipped, public chat "
                            + (int)(DateTime.Now - this.lastPublicChatDateTime).TotalSeconds
                            + "s ago");
                    }
                } else if (d.TotalSeconds > Constants.RANDOM_CHAT_TIMER) {
                    Console.WriteLine("ランダムな発言");
                    Random r = new System.Random();
                    int max = 2; // 0-1
                    int nextAction = r.Next(0, max);
                    if (nextAction == 0) {
                        int ramdomGestureNum = r.Next(0, 10); // 0-9
                        this.gestures.PlayRandom(this.mclient, ramdomGestureNum);
                        this.lastChatDateTime = DateTime.Now;
                    } else if (nextAction == 1) {
                        List<string> recentLines;
                        lock (this.recentChatTimes) { recentLines = new List<string>(this.recentChatLines); }
                        idletalkcommand.rondomMessage(recentLines, this.lastPublicChatDateTime);
                    }
                }
            }

            // 姿勢保持中と会話中 (5分以内に話しかけられた) は
            // うろうろの立ち上がり・ランダム行動を回さない。
            // loiter自体は切り、会話が終わっても座位を崩さない。
            if (this.PostureHeld && this.loiter) {
                this.loiter = false;
                this.explicitLoiter = false;
                if ((DateTime.Now - this.lastLoiterSkipLog).TotalMinutes >= 1) {
                    this.lastLoiterSkipLog = DateTime.Now;
                    Console.WriteLine("loiter: skipped reason=posture-held held=" + this.postureHoldReason);
                }
            }
            bool loiterInConversation = (DateTime.Now - this.lastIncomingChatDateTime).TotalMinutes < 5;
            bool loiterBlockedByConversation = LoiterGate.BlockedByConversation(
                this.loiter, dancing, loiterInConversation, this.explicitLoiter);
            if (loiterBlockedByConversation) {
                // 会話が終わった直後に即ランダム行動しないよう進める。
                this.lastLoiterDateTime = DateTime.Now;
                if ((DateTime.Now - this.lastLoiterSkipLog).TotalMinutes >= 1) {
                    this.lastLoiterSkipLog = DateTime.Now;
                    Console.WriteLine("loiter: skipped reason=in-conversation");
                }
            }
            if (LoiterGate.ShouldRun(this.loiter, dancing, loiterInConversation, this.explicitLoiter)) {

                TimeSpan d = DateTime.Now - this.lastLoiterDateTime;
                if (d.TotalSeconds > Constants.LOITER_TIMER) {
                    // 引っかかり検知: 目標が遠いのにほとんど動けていなければ壁などに
                    // ぶつかり続けているとみなす。段階1 (issue #208):
                    // 引っかかった方向をそのうろうろの間だけ覚えて避け、
                    // 逃げは逆向き固定でなく左右も試し、距離は3〜5mの近めにする。
                    // ログは目標距離と方向の粗い区分だけ (座標・リージョン名なし)。
                    if (this.loiterTargetPos.HasValue) {
                        Vector3 nowPos = this.mclient.Self.SimPosition;
                        float toTarget = Vector3.Distance(nowPos, this.loiterTargetPos.Value);
                        float moved = Vector3.Distance(nowPos, this.loiterMoveStartPos);
                        if (toTarget > 2f && moved < 0.5f) {
                            // 日別指標: ジャーナルの loiter stuck と
                            // 同じ判定を数える。経路は打ち切り、
                            // 最終目標は未到達として閉じる。
                            this.walkMapRecorder.RecordLoiterStuck(
                                DateTime.UtcNow,
                                this.walkMapConfig.Current.Mode);
                            if (this.walkRouteActive)
                                this.walkMapRecorder.RecordRouteAbandoned(
                                    DateTime.UtcNow);
                            this.walkRouteActive = false;
                            this.loiterGoalPos = null;
                            // 段階3: 経路は捨て、引っかかった辺を
                            // しばらく避けて再計画させる。
                            this.walkRouteWaypoints.Clear();
                            if (this.walkMapConfig.Current.Mode
                                    == WalkMapMode.On
                                    && this.mclient.Network.CurrentSim != null)
                                this.walkMapRecorder.BlockEdgeTemporarily(
                                    this.mclient.Network.CurrentSim.Name,
                                    nowPos.X, nowPos.Y,
                                    this.loiterTargetPos.Value.X,
                                    this.loiterTargetPos.Value.Y,
                                    DateTime.UtcNow);
                            double stuckAngle = Math.Atan2(
                                this.loiterTargetPos.Value.Y - nowPos.Y,
                                this.loiterTargetPos.Value.X - nowPos.X);
                            this.loiterAvoidance.RecordStuck(stuckAngle, DateTime.UtcNow);
                            var (escapeAngle, escapeKind) = LoiterAvoidance.EscapeDirection(
                                stuckAngle, this.loiterStuckAttempt++);
                            float escapeDistance = 3f
                                + (float)new System.Random().NextDouble() * 2f;
                            Vector3 escape = new Vector3(
                                Math.Clamp(nowPos.X
                                    + (float)Math.Cos(escapeAngle) * escapeDistance, 1f, 255f),
                                Math.Clamp(nowPos.Y
                                    + (float)Math.Sin(escapeAngle) * escapeDistance, 1f, 255f),
                                nowPos.Z);
                            Console.WriteLine("loiter stuck: moved=" + moved.ToString("0.0")
                                + "m targetDist=" + toTarget.ToString("0.0") + "m"
                                + " dir=" + LoiterAvoidance.SectorName(stuckAngle)
                                + " escape=" + escapeKind
                                + " escapeDist=" + escapeDistance.ToString("0.0") + "m");
                            this.mclient.Self.AutoPilotCancel();
                            this.mclient.Self.Movement.TurnToward(escape);
                            this.mclient.Self.Movement.SendUpdate(false);
                            uint rx, ry;
                            Utils.LongToUInts(this.mclient.Network.CurrentSim.Handle, out rx, out ry);
                            this.mclient.Self.AutoPilot(escape.X + rx, escape.Y + ry, escape.Z - 2f);
                            this.loiterTargetPos = escape;
                            this.loiterMoveStartPos = nowPos;
                            // 次の目標も近めに選び直す。
                            this.loiterNearTarget = true;
                            this.lastLoiterDateTime = DateTime.Now;
                            return;
                        }
                        if (this.walkRouteWaypoints.Count > 0) {
                            // 経路の途中。中継点の受け渡しは1秒タイマーが
                            // 行うので、ここでは行動を選び直さない。
                            this.lastLoiterDateTime = DateTime.Now;
                            return;
                        }
                        // うろうろ周期の終了で目標と経路を閉じる。
                        // 最終目標へ水平2m以内なら到達/経路完了、
                        // そうでなければ未到達/経路打ち切り。
                        if (this.loiterGoalPos.HasValue) {
                            double goalDx = this.loiterGoalPos.Value.X
                                - nowPos.X;
                            double goalDy = this.loiterGoalPos.Value.Y
                                - nowPos.Y;
                            if (Math.Sqrt(goalDx * goalDx
                                    + goalDy * goalDy) <= 2.0)
                                this.walkMapRecorder.RecordLoiterReached(
                                    DateTime.UtcNow,
                                    this.walkMapConfig.Current.Mode);
                            this.loiterGoalPos = null;
                        }
                        if (this.walkRouteActive) {
                            double targetDx = this.loiterTargetPos.Value.X
                                - nowPos.X;
                            double targetDy = this.loiterTargetPos.Value.Y
                                - nowPos.Y;
                            if (Math.Sqrt(targetDx * targetDx
                                    + targetDy * targetDy) <= 2.0)
                                this.walkMapRecorder.RecordRouteCompleted(
                                    DateTime.UtcNow);
                            else
                                this.walkMapRecorder.RecordRouteAbandoned(
                                    DateTime.UtcNow);
                            this.walkRouteActive = false;
                        }
                        this.loiterTargetPos = null;
                        this.loiterStuckAttempt = 0;
                    }
                    Random r = new System.Random();
                    int nextAction = r.Next(0, 20); // 0-19
                    standupcommand.setCurrentAnims(this.currentAnims);
                    standupcommand.Execute(UUID.Zero, "", "", 0);

                    if (nextAction < 8) { // move
                        // 段階1 (issue #208): 直近で引っかかった方向を避けて
                        // 目標を選ぶ。引っかかり直後は現在地から3〜5mの近め。
                        // ログは目標距離と方向の粗い区分だけ (座標は出さない)。
                        Vector3 nowPos = this.mclient.Self.SimPosition;
                        bool near = this.loiterNearTarget;
                        this.loiterNearTarget = false;
                        var walkMode = this.walkMapConfig.Current.Mode;
                        bool routing = walkMode == WalkMapMode.On
                            && this.mclient.Network.CurrentSim != null;
                        double pickX = 0, pickY = 0;
                        double pickZ = this.loiterStartRegionPos.Z;
                        bool pickedFromMap = false;
                        if (routing) {
                            // 段階3: 通行実績のあるセルとその縁から選ぶ。
                            // 引っかかり方向なら引き直し、それでも駄目なら
                            // 従来の選び方へ倒す。
                            for (int attempt = 0; attempt < 3
                                    && !pickedFromMap; attempt++) {
                                var mapPick = this.walkMapRecorder
                                    .TryPickTarget(
                                        this.mclient.Network.CurrentSim!.Name,
                                        r, this.loiterStartRegionPos.X,
                                        this.loiterStartRegionPos.Y,
                                        this.loiterStartRegionPos.Z,
                                        nowPos.X, nowPos.Y,
                                        Constants.LOITER_RADIUS, near,
                                        DateTime.UtcNow);
                                if (mapPick == null) break;
                                double angle = Math.Atan2(
                                    mapPick.Value.Y - nowPos.Y,
                                    mapPick.Value.X - nowPos.X);
                                if (this.loiterAvoidance.IsAvoided(
                                        angle, DateTime.UtcNow))
                                    continue;
                                (pickX, pickY, pickZ) = mapPick.Value;
                                pickedFromMap = true;
                            }
                        }
                        if (!pickedFromMap) {
                            var pick = this.loiterAvoidance.PickTarget(r,
                                this.loiterStartRegionPos.X, this.loiterStartRegionPos.Y,
                                nowPos.X, nowPos.Y,
                                Constants.LOITER_RADIUS, near, DateTime.UtcNow);
                            if (pick != null) {
                                (pickX, pickY) = pick.Value;
                            } else {
                                pickX = this.loiterStartRegionPos.X
                                    + r.Next(Constants.LOITER_RADIUS * -1, Constants.LOITER_RADIUS);
                                pickY = this.loiterStartRegionPos.Y
                                    + r.Next(Constants.LOITER_RADIUS * -1, Constants.LOITER_RADIUS);
                            }
                        }
                        Vector3 newDirection = new Vector3(
                            (float)pickX, (float)pickY, (float)pickZ);
                        double targetDistance = Math.Sqrt(
                            Math.Pow(pickX - nowPos.X, 2)
                            + Math.Pow(pickY - nowPos.Y, 2));
                        Console.WriteLine("loiter move: targetDist="
                            + targetDistance.ToString("0.0") + "m dir="
                            + LoiterAvoidance.SectorName(Math.Atan2(
                                pickY - nowPos.Y, pickX - nowPos.X))
                            + (near ? " near" : "")
                            + (pickedFromMap ? " mapTarget" : ""));

                        if (this.mclient.Network.CurrentSim != null) {
                            // 日別指標: 最終目標を選んで移動を発行する
                            // 回数 (中継点・逃げ移動は含めない)。
                            this.walkMapRecorder.RecordLoiterMove(
                                DateTime.UtcNow, walkMode);
                            this.loiterGoalPos = new Vector3(
                                (float)pickX, (float)pickY, (float)pickZ);
                            if (this.walkRouteActive)
                                this.walkMapRecorder.RecordRouteAbandoned(
                                    DateTime.UtcNow);
                            this.walkRouteActive = false;
                            this.walkRouteWaypoints.Clear();
                            WalkMapRoute? route = routing
                                ? this.walkMapRecorder.TryPlanRoute(
                                    this.mclient.Network.CurrentSim.Name,
                                    nowPos.X, nowPos.Y, nowPos.Z,
                                    pickX, pickY, pickZ,
                                    this.loiterStartRegionPos.X,
                                    this.loiterStartRegionPos.Y,
                                    Constants.LOITER_RADIUS,
                                    DateTime.UtcNow)
                                : null;
                            if (route != null && route.Waypoints.Count > 0) {
                                this.walkRouteActive = true;
                                Console.WriteLine("walkmap route: waypoints="
                                    + route.Waypoints.Count
                                    + " knownEdges=" + route.KnownEdges
                                    + " unknownEdges=" + route.UnknownEdges
                                    + " hardEdges=" + route.HardEdges);
                                var first = route.Waypoints[0];
                                foreach (var waypoint in route.Waypoints.Skip(1))
                                    this.walkRouteWaypoints.Enqueue(new Vector3(
                                        (float)waypoint.X, (float)waypoint.Y,
                                        (float)waypoint.Z));
                                this.IssueLoiterMove(new Vector3(
                                    (float)first.X, (float)first.Y,
                                    (float)first.Z));
                            } else {
                                this.IssueLoiterMove(newDirection);
                            }
                        }
                    } else if (nextAction < 12 ) { // sit
                        this.findRandomObject();
                        Primitive? targetPrim = this.getNextPrim();
                        if (targetPrim != null) {
                            this.RequestSitAndVerify(targetPrim.ID, UUID.Zero,
                                0, "loiter-sit");
                        }

                    } else if (nextAction < 13 ) { // dance
                        string target = this.mclient.Network.CurrentSim.Name.ToString() + "/" + this.loiterStartRegionPos.X + "/" + this.loiterStartRegionPos.Y + "/" + this.loiterStartRegionPos.Z;
                        //this.mclient.Say(UUID.Zero, target, 0, 0);
                        teleportcommand.setTarget(target);
                        teleportcommand.Execute(UUID.Zero, "", "", 0);
                        this.randomDance();
                    } else { // nothing

                    }

                    this.lastLoiterDateTime = DateTime.Now;
                }


            }

        }

        // 場所ごとの行動候補から、気分で選んで自律行動する。
        // 会話中・ダンス中・追従中は切り替えない (姿勢を維持する)。
        // 天井や壁にはまって動けなくなったら巡回地点へ戻る。
        // 高さでは判断しない (建物内や高低差で誤判定するため)。
        // うろうろ中・座っていない・踊っていない・会話中でないのに
        // 3分間ほぼ位置が変わらなければ、はまっているとみなす。
        private void CheckStuck() {
            if (!this.mclient.Network.Connected) return;
            bool inConversation = (DateTime.Now - this.lastIncomingChatDateTime).TotalMinutes < 5;
            bool shouldMove = this.loiter && !this.dancing && this.followTargetId == UUID.Zero
                && this.mclient.Self.SittingOn == 0
                && (!inConversation || this.explicitLoiter);
            Vector3 pos = this.mclient.Self.SimPosition;
            if (!shouldMove || pos == Vector3.Zero) {
                this.stuckWatchSince = DateTime.MinValue;
                return;
            }
            if (this.stuckWatchSince == DateTime.MinValue
                    || Vector3.Distance(pos, this.stuckWatchPos) > 1f) {
                this.stuckWatchPos = pos;
                this.stuckWatchSince = DateTime.UtcNow;
                return;
            }
            if ((DateTime.UtcNow - this.stuckWatchSince).TotalMinutes < 3) return;
            if ((DateTime.UtcNow - this.lastStuckReturn).TotalMinutes < 10) return;
            var place = this.patrol.CurrentPlace();
            if (place == null) return;
            Console.WriteLine("stuck watchdog: not moved for 3min at <"
                + pos.X.ToString("F1") + "," + pos.Y.ToString("F1") + "," + pos.Z.ToString("F1")
                + ">, returning to " + place.Name);
            this.lastStuckReturn = DateTime.UtcNow;
            this.stuckWatchSince = DateTime.MinValue;
            this.loiter = false;
            this.explicitLoiter = false;
            this.mclient.Self.AutoPilotCancel();
            standupcommand.setCurrentAnims(this.currentAnims);
            standupcommand.Execute(UUID.Zero, "", "", 0);
            bool ok = this.mclient.Self.TeleportAsync(place.Sim, new Vector3(place.X, place.Y, place.Z), new System.Threading.CancellationTokenSource(System.TimeSpan.FromSeconds(60)).Token).GetAwaiter().GetResult();
            if (!ok) Console.WriteLine("stuck watchdog: " + this.mclient.Self.TeleportMessage);
        }

        private void AutonomousBehavior() {
            if (!this.mclient.Network.Connected) return;
            if (DateTime.UtcNow < this.nextBehaviorAt) return;
            var place = this.patrol.CurrentPlace();
            bool inSandbox = place != null
                && string.Equals(place.Kind, "sandbox", StringComparison.OrdinalIgnoreCase);
            bool inConversation = (DateTime.Now - this.lastIncomingChatDateTime).TotalMinutes < 5
                || this.dancing || this.followTargetId != UUID.Zero;
            // 座る依頼に応じた姿勢保持中は自律行動で崩さない
            // (サンドボックスの物作りは止めない)。
            if (this.PostureHeld && !inSandbox) {
                this.nextBehaviorAt = DateTime.UtcNow.AddMinutes(1);
                return;
            }
            // サンドボックスでは近くの会話で物作りを止めない
            if (inConversation && !inSandbox) {
                this.nextBehaviorAt = DateTime.UtcNow.AddMinutes(1);
                return;
            }
            var actions = place?.Actions;
            if (actions == null || actions.Count == 0) {
                this.nextBehaviorAt = DateTime.UtcNow.AddMinutes(1);
                return;
            }
            // build はサンドボックスと明記された場所でのみ候補にする
            actions = actions.FindAll(a => a != "build"
                || string.Equals(place.Kind, "sandbox", StringComparison.OrdinalIgnoreCase));
            if (this.quietMode && !inSandbox) {
                // イベント中は座る・立つ・ぼーっとするだけにする
                actions = actions.FindAll(a => a == "sit_chair" || a == "stand" || a == "idle");
                if (actions.Count == 0) actions = new List<string> { "idle" };
            }
            if (this.eventCrowdActive && !inSandbox) {
                // イベント混雑中はうろうろを始めない。端で座るか、
                // 立つ・ぼーっとするだけにする (つな発案)。
                actions = actions.FindAll(a => a == "sit_chair" || a == "stand" || a == "idle");
                if (actions.Count == 0) actions = new List<string> { "idle" };
            }
            if (this.eventJoinActive && !this.quietMode && !inSandbox) {
                // はっちゃけモード中は、既存のランダムジェスチャーを
                // 候補へ多めに入れて一緒に盛り上がる (新しい発言や
                // 連投は作らない)。場所の Actions に sit_pad が
                // あればダンスパッドも従来どおり候補に残る。
                // 発言量ベースの quietMode が立っている間はそちらを
                // 優先し、盛り上がり行動を足さない (Geminiレビュー)。
                actions = new List<string>(actions) { "join_gesture", "join_gesture" };
            }
            if (actions.Count == 0) {
                this.nextBehaviorAt = DateTime.UtcNow.AddMinutes(1);
                return;
            }
            // 同じ行動の連続もあり。3〜10分ごとに選び直す。
            string next = actions[this.behaviorRandom.Next(actions.Count)];
            this.nextBehaviorAt = DateTime.UtcNow.AddMinutes(3 + this.behaviorRandom.Next(8));
            if (next == this.currentBehavior && next != "loiter") return;
            this.currentBehavior = next;
            Console.WriteLine("behavior: " + next + " at " + place.Name);
            switch (next) {
                case "loiter":
                    this.loiterCommand(UUID.Zero, "", "", 0);
                    break;
                case "sit_pad":
                    this.loiter = false;
                    this.explicitLoiter = false;
                    this.sitDancePad(holdPosture: false);
                    break;
                case "sit_chair":
                    this.loiter = false;
                    this.explicitLoiter = false;
                    this.sitChair(holdPosture: false);
                    break;
                case "stand":
                    this.loiter = false;
                    this.explicitLoiter = false;
                    this.standCommand(UUID.Zero, "", "", 0);
                    break;
                case "idle":
                    this.loiter = false;
                    this.explicitLoiter = false;
                    break;
                case "join_gesture":
                    // はっちゃけモード専用の仮想候補: 既存の
                    // ランダムジェスチャーを1回だけ再生する。
                    this.loiter = false;
                    this.explicitLoiter = false;
                    this.gestures.PlayRandom(this.mclient,
                        this.behaviorRandom.Next(0, 10));
                    break;
                case "build":
                    this.loiter = false;
                    this.explicitLoiter = false;
                    if (this.buildObject == null) this.buildObject = new BuildObject(this.mclient, this.firstname, this.runtimeState);
                    this.buildObject.BuildInSandbox(new Vector3(place.X, place.Y, place.Z));
                    break;
            }
        }

        private void findRandomObject() {
            float radius = 5;
            Vector3 location = this.mclient.Self.SimPosition;
            List<Primitive> prims = this.mclient.Network.CurrentSim.ObjectsPrimitives.Values.Where(
                delegate(Primitive prim)
                {
                    Vector3 pos = prim.Position;
                    return ((prim.ParentID == 0) && (pos != Vector3.Zero) && (Vector3.Distance(pos, location) < radius));
                }
            ).ToList();

            // *** request properties of these objects ***
            bool complete = RequestObjectProperties(prims, 250);

            this.MovementTargetPrims = new List<Primitive>(prims);

        }

        private bool RequestObjectProperties(List<Primitive> objects, int msPerRequest)
        {
            // Create an array of the local IDs of all the prims we are requesting properties for
            uint[] localids = new uint[objects.Count];

            lock (PrimsWaiting)
            {
                PrimsWaiting.Clear();

                for (int i = 0; i < objects.Count; ++i)
                {
                    localids[i] = objects[i].LocalID;
                    PrimsWaiting.Add(objects[i].ID, objects[i]);
                }
            }

            this.mclient.Objects.SelectObjects(this.mclient.Network.CurrentSim, localids);

            return AllPropertiesReceived.WaitOne(2000 + msPerRequest * objects.Count, false);
        }

        void Objects_OnObjectProperties(object? sender, ObjectPropertiesEventArgs e)
        {
            lock (PrimsWaiting)
            {
                Primitive? prim;
                if (PrimsWaiting.TryGetValue(e.Properties.ObjectID, out prim))
                {
                    prim.Properties = e.Properties;
                }
                PrimsWaiting.Remove(e.Properties.ObjectID);

                if (PrimsWaiting.Count == 0)
                    AllPropertiesReceived.Set();
            }
        }

        void Network_OnCurrentSimChanged(object? sender, SimChangedEventArgs e) {
            Console.WriteLine("OnCurrentSimChanged:" + e.ToString());
            this.ProbeEnvironment("sim-changed");
            this.ProbePrimSurvey("sim-changed");
        }

        // 座る対象の候補スナップショット (issue #163 第1段階)。
        // 現在シムのプリムだけを対象にし (シム境界を跨がない)、
        // 子プリムはワールド座標へ合成する。名前取得は非同期
        // スナップショット+タイムアウト+キャッシュで、既存の
        // ブロック待ち共有キュー (PrimsWaiting) と競合しない
        // 専用ハンドラ方式 (診断実装 PR #165 と同じ)。
        private List<PrimSurveyDiagnostics.PrimNode> PrimNodes(
                List<Primitive> prims) =>
            prims.Select(p => new PrimSurveyDiagnostics.PrimNode(
                p.LocalID, p.ParentID, p.Position.X, p.Position.Y, p.Position.Z,
                p.Rotation.X, p.Rotation.Y, p.Rotation.Z, p.Rotation.W)).ToList();

        private async Task<SitCandidateSelection.Snapshot> GetSitCandidatesAsync(
                UUID fromUUID, string fromName, CancellationToken token) {
            var sim = this.mclient.Network.CurrentSim;
            if (sim == null || !this.mclient.Network.Connected)
                return SitCandidateSelection.Empty("no-sim");
            var prims = sim.ObjectsPrimitives.Values.ToList();
            var avatars = sim.ObjectsAvatars.Values.ToList();
            var avatarLocalIds = new HashSet<uint>(avatars.Select(a => a.LocalID));
            var occupied = new HashSet<uint>(
                avatars.Where(a => a.ParentID != 0).Select(a => a.ParentID));
            if (this.mclient.Self.SittingOn != 0)
                occupied.Add(this.mclient.Self.SittingOn);
            var nodes = this.PrimNodes(prims);
            var resolved = PrimSurveyDiagnostics.ResolveWorldPositions(nodes, avatarLocalIds)
                .ToDictionary(r => r.LocalId);
            var byLocalId = prims.ToDictionary(p => p.LocalID);
            uint RootOf(Primitive prim) {
                var seen = new HashSet<uint>();
                Primitive current = prim;
                while (current.ParentID != 0 && seen.Add(current.LocalID)
                        && byLocalId.TryGetValue(current.ParentID, out var parent))
                    current = parent;
                return current.LocalID;
            }
            Vector3 botPosition = this.mclient.Self.SimPosition;
            Avatar? speaker = avatars.FirstOrDefault(a => a.ID == fromUUID);
            // 座っている話者は座席プリムの子で Position / Rotation が
            // 親相対値になるため、親チェーンからワールド座標へ合成する。
            // 解決できない場合は話者位置を使わない (方向を推測しない)。
            var speakerWorld = speaker == null ? null
                : PrimSurveyDiagnostics.ResolveAvatarWorldPosition(
                    speaker.ParentID,
                    speaker.Position.X, speaker.Position.Y, speaker.Position.Z,
                    speaker.Rotation.X, speaker.Rotation.Y,
                    speaker.Rotation.Z, speaker.Rotation.W,
                    nodes, avatarLocalIds);
            Vector3? speakerPosition = speakerWorld is { Resolved: true }
                ? new Vector3(speakerWorld.X, speakerWorld.Y, speakerWorld.Z)
                : null;
            // 名前取得はリンクセット多様性+話者/BOT近傍優先で上限
            // 件数まで (近い順だけだと装飾プリムで枠が埋まり実在の
            // 椅子の名前が取れない)。キャッシュ命中分は取得し直さない。
            var nearbyAll = prims
                .Where(p => resolved.TryGetValue(p.LocalID, out var r)
                    && r.Resolved && !r.Attached
                    && Vector3.Distance(new Vector3(r.X, r.Y, r.Z), botPosition)
                        <= SitCandidateSelection.MaxBotDistance)
                .ToList();
            var fetchIds = new HashSet<uint>(SitCandidateSelection.SelectNameFetch(
                nearbyAll.Select(p => {
                    var r = resolved[p.LocalID];
                    var pos = new Vector3(r.X, r.Y, r.Z);
                    return new SitCandidateSelection.NameFetchInput(
                        p.LocalID, RootOf(p),
                        Vector3.Distance(pos, botPosition),
                        speakerPosition == null ? null
                            : Vector3.Distance(pos, speakerPosition.Value));
                }).ToList(),
                SitCandidateSelection.MaxNameFetch));
            var nearby = nearbyAll.Where(p => fetchIds.Contains(p.LocalID)).ToList();
            var names = new Dictionary<UUID, string>();
            var missing = new List<Primitive>();
            lock (this.sitNameCacheGate) {
                DateTime now = DateTime.UtcNow;
                foreach (var prim in nearby) {
                    if (this.sitNameCache.TryGetValue(prim.ID, out var cached)
                            && now - cached.At < TimeSpan.FromMinutes(10))
                        names[prim.ID] = cached.Name;
                    else if (prim.Properties?.Name != null)
                        names[prim.ID] = prim.Properties.Name;
                    else missing.Add(prim);
                }
            }
            int nameReceived = names.Count;
            if (missing.Count > 0) {
                var fetched = new System.Collections.Concurrent.ConcurrentDictionary<UUID, string>();
                var missingIds = new HashSet<UUID>(missing.Select(p => p.ID));
                var allReceived = new TaskCompletionSource<bool>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                EventHandler<ObjectPropertiesEventArgs> handler = (sender, e) => {
                    if (!missingIds.Contains(e.Properties.ObjectID)) return;
                    fetched[e.Properties.ObjectID] = e.Properties.Name ?? "";
                    if (fetched.Count >= missingIds.Count) allReceived.TrySetResult(true);
                };
                this.mclient.Objects.ObjectProperties += handler;
                try {
                    this.mclient.Objects.SelectObjects(sim,
                        missing.Select(p => p.LocalID).ToArray());
                    await Task.WhenAny(allReceived.Task,
                        Task.Delay(3000, token));
                } finally {
                    this.mclient.Objects.ObjectProperties -= handler;
                }
                lock (this.sitNameCacheGate) {
                    foreach (var pair in fetched) {
                        names[pair.Key] = pair.Value;
                        this.sitNameCache[pair.Key] = (pair.Value, DateTime.UtcNow);
                    }
                    if (this.sitNameCache.Count > 512) {
                        foreach (var stale in this.sitNameCache
                                .OrderBy(pair => pair.Value.At)
                                .Take(this.sitNameCache.Count - 512)
                                .Select(pair => pair.Key).ToArray())
                            this.sitNameCache.Remove(stale);
                    }
                }
                nameReceived = names.Count;
            }
            var inputs = prims.Select(p => {
                var r = resolved[p.LocalID];
                return new SitCandidateSelection.PrimInput(
                    p.LocalID, RootOf(p), p.ID, r.X, r.Y, r.Z,
                    r.Attached, r.Resolved,
                    names.TryGetValue(p.ID, out var name) ? name : null);
            }).ToList();
            Vector3? Forward(Quaternion rotation) {
                Vector3 forward = Vector3.UnitX * rotation;
                return forward == Vector3.Zero ? null : forward;
            }
            return SitCandidateSelection.Build(inputs, occupied,
                botPosition, speakerPosition,
                speakerWorld is { Resolved: true }
                    ? Forward(new Quaternion(speakerWorld.Qx, speakerWorld.Qy,
                        speakerWorld.Qz, speakerWorld.Qw))
                    : null,
                Forward(this.mclient.Self.SimRotation),
                nearby.Count, nameReceived,
                speakerWorld?.Seated ?? false,
                speaker == null ? "missing" : speakerWorld!.Source);
        }

        // 座る対象の実行時再検証。対象が同じシムに存在し、距離上限
        // 内で、占有されていないこと。子プリムはワールド座標で見る。
        private bool SitTargetStillValid(UUID target) {
            var sim = this.mclient.Network.CurrentSim;
            if (sim == null || target == UUID.Zero) return false;
            var prims = sim.ObjectsPrimitives.Values.ToList();
            var prim = prims.FirstOrDefault(p => p.ID == target);
            if (prim == null) return false;
            var avatars = sim.ObjectsAvatars.Values.ToList();
            if (avatars.Any(a => a.ParentID == prim.LocalID
                    && a.ID != this.mclient.Self.AgentID)) return false;
            var avatarLocalIds = new HashSet<uint>(avatars.Select(a => a.LocalID));
            var nodes = this.PrimNodes(prims);
            var resolved = PrimSurveyDiagnostics.ResolveWorldPositions(nodes, avatarLocalIds)
                .FirstOrDefault(r => r.LocalId == prim.LocalID);
            if (resolved == null || !resolved.Resolved || resolved.Attached)
                return false;
            double distance = Vector3.Distance(
                new Vector3(resolved.X, resolved.Y, resolved.Z),
                this.mclient.Self.SimPosition);
            return distance <= SitCandidateSelection.MaxExecuteDistance;
        }

        // 周囲プリムの実データ診断 (issue #163 第0段階)。「あれに
        // 座って」の対象解決へ進む前に、子プリム比率・名前取得の
        // 成功率と所要時間・座席らしい名前の分布・占有判定の可否を
        // intent: prim-survey ログへ要約する。オブジェクト名・UUID・
        // 所有者は出さず、分類件数だけを出す。候補選択や実行はしない。
        void ProbePrimSurvey(string trigger) {
            var sim = this.mclient.Network.CurrentSim;
            string regionName = sim?.Name ?? "";
            string regionKey = regionName + "@" + (sim?.Handle.ToString() ?? "");
            if (regionName.Length == 0 || regionKey == this.lastPrimSurveyRegion) return;
            this.lastPrimSurveyRegion = regionKey;
            _ = Task.Run(async () => {
                try {
                    // 到着直後は周囲オブジェクトがまだ届いていないことが
                    // あるので、落ち着くまで待ってから数える。
                    await Task.Delay(30000);
                    var current = this.mclient.Network.CurrentSim;
                    if (!this.mclient.Network.Connected || current == null
                            || current.Name != regionName) {
                        Console.WriteLine("intent: prim-survey skipped region="
                            + EnvironmentDiagnostics.SafeName(regionName)
                            + " reason=region-changed");
                        // 戻ってきたときに再調査できるよう印を外す。
                        if (this.lastPrimSurveyRegion == regionKey)
                            this.lastPrimSurveyRegion = "";
                        return;
                    }
                    await this.SurveyPrimsAsync(trigger, regionName, current);
                } catch (Exception ex) {
                    Console.WriteLine("intent: prim-survey error region="
                        + EnvironmentDiagnostics.SafeName(regionName)
                        + " error=" + ex.GetType().Name + ": " + ex.Message);
                }
            });
        }

        async Task SurveyPrimsAsync(string trigger, string regionName, Simulator sim) {
            var prims = sim.ObjectsPrimitives.Values.ToList();
            var avatars = sim.ObjectsAvatars.Values.ToList();
            var avatarLocalIds = new HashSet<uint>(avatars.Select(a => a.LocalID));
            var nodes = this.PrimNodes(prims);
            var resolved = PrimSurveyDiagnostics.ResolveWorldPositions(nodes, avatarLocalIds);
            Vector3 self = this.mclient.Self.SimPosition;
            double Distance(PrimSurveyDiagnostics.ResolvedPrim p) {
                double dx = p.X - self.X, dy = p.Y - self.Y, dz = p.Z - self.Z;
                return Math.Sqrt(dx * dx + dy * dy + dz * dz);
            }
            var nearby = resolved.Where(p => p.Resolved && Distance(p) < 20).ToList();
            var primLocalIds = new HashSet<uint>(prims.Select(p => p.LocalID));
            int avatarsParented = avatars.Count(a => a.ParentID != 0);
            int avatarParentResolved = avatars.Count(
                a => a.ParentID != 0 && primLocalIds.Contains(a.ParentID));

            // 名前取得の標本: 近くの非装着プリムを近い順に最大60件。
            // 既存の共有待ち行列 (PrimsWaiting) と競合しないよう、
            // 専用ハンドラで受けてタイムアウトつきで待つ。
            var byLocalId = prims.ToDictionary(p => p.LocalID);
            var sample = nearby.Where(p => !p.Attached)
                .OrderBy(Distance).Take(60)
                .Select(p => byLocalId[p.LocalId]).ToList();
            var names = new System.Collections.Concurrent.ConcurrentDictionary<UUID, string>();
            var sampleIds = new HashSet<UUID>(sample.Select(p => p.ID));
            var allReceived = new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            EventHandler<ObjectPropertiesEventArgs> handler = (sender, e) => {
                if (!sampleIds.Contains(e.Properties.ObjectID)) return;
                names[e.Properties.ObjectID] = e.Properties.Name ?? "";
                if (names.Count >= sampleIds.Count) allReceived.TrySetResult(true);
            };
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            if (sample.Count > 0) {
                this.mclient.Objects.ObjectProperties += handler;
                try {
                    this.mclient.Objects.SelectObjects(sim,
                        sample.Select(p => p.LocalID).ToArray());
                    await Task.WhenAny(allReceived.Task, Task.Delay(8000));
                } finally {
                    this.mclient.Objects.ObjectProperties -= handler;
                }
            }
            stopwatch.Stop();

            Console.WriteLine(PrimSurveyDiagnostics.Summarize(
                new PrimSurveyDiagnostics.Survey(
                    trigger, regionName,
                    prims.Count,
                    prims.Count(p => p.ParentID == 0),
                    prims.Count(p => p.ParentID != 0),
                    resolved.Count(p => p.Attached),
                    resolved.Count(p => !p.Resolved),
                    nearby.Count,
                    nearby.Count(p => p.ParentId == 0),
                    nearby.Count(p => p.ParentId != 0),
                    nearby.Count(p => p.Attached),
                    avatars.Count, avatarsParented, avatarParentResolved,
                    sample.Count, names.Count, stopwatch.ElapsedMilliseconds,
                    names.Values.ToList())));
        }

        // SL環境情報 (EEP) の取得診断 (issue #153)。リージョンが
        // 変わるたびにリージョン／パーセル環境の取得を試み、成否と
        // 中身の要約を environment: ログに残す。取れない・イベントが
        // 来ない場合も、その事実がログで分かる形にする。会話には
        // まだ使わない。
        void ProbeEnvironment(string trigger) {
            var sim = this.mclient.Network.CurrentSim;
            string regionName = sim?.Name ?? "";
            string regionKey = regionName + "@" + (sim?.Handle.ToString() ?? "");
            if (regionName.Length == 0 || regionKey == this.lastEnvironmentRegion) return;
            this.lastEnvironmentRegion = regionKey;
            // 別のリージョンの空を言わないよう、取得し直すまで捨てる。
            this.skySnapshot = null;
            int eventsBefore = this.environmentEventCount;
            Console.WriteLine("environment: probe trigger=" + trigger
                + " region=" + EnvironmentDiagnostics.SafeName(regionName)
                + " events=" + eventsBefore);
            _ = Task.Run(async () => {
                // 移動直後はパーセル情報が追いついていないことがあるので少し待つ。
                await Task.Delay(5000);
                if (!this.mclient.Network.Connected
                        || this.mclient.Network.CurrentSim?.Name != regionName) {
                    Console.WriteLine("environment: probe skipped region="
                        + EnvironmentDiagnostics.SafeName(regionName)
                        + " reason=region-changed");
                    return;
                }
                await this.FetchEnvironmentAsync("region", regionName,
                    token => this.mclient.Environment.GetRegionEnvironmentAsync(token));
                var parcel = this.mclient.Parcels.CurrentParcel;
                if (parcel != null && parcel.LocalID > 0) {
                    int parcelId = parcel.LocalID;
                    await this.FetchEnvironmentAsync("parcel", regionName,
                        token => this.mclient.Environment.GetParcelEnvironmentAsync(parcelId, token));
                } else {
                    Console.WriteLine("environment: scope=parcel region="
                        + EnvironmentDiagnostics.SafeName(regionName)
                        + " result=skipped reason=parcel-unknown");
                }
                Console.WriteLine("environment: probe done region="
                    + EnvironmentDiagnostics.SafeName(regionName)
                    + " events=" + this.environmentEventCount
                    + " newEvents=" + (this.environmentEventCount - eventsBefore));
            });
        }

        // 取得できた環境情報を空の一言用に保持する。パーセル環境は
        // リージョン環境より優先されるため、同じリージョンでは
        // parcel 系の取得で上書きし、region 系では上書きしない。
        void UpdateSkySnapshot(string scope, string regionName,
                LibreMetaverse.Messages.Linden.ExtEnvironmentMessage? message) {
            var snapshot = SkyRemark.Parse(scope, regionName, message, DateTime.UtcNow);
            if (snapshot == null) return;
            var current = this.skySnapshot;
            bool currentIsParcel = current != null && current.Scope.StartsWith("parcel");
            bool newIsParcel = scope.StartsWith("parcel");
            if (current != null && current.Region == regionName
                    && currentIsParcel && !newIsParcel) return;
            this.skySnapshot = snapshot;
        }

        async Task FetchEnvironmentAsync(string scope, string regionName,
                Func<CancellationToken, Task<LibreMetaverse.Messages.Linden.ExtEnvironmentMessage?>> fetch) {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            try {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var message = await fetch(cts.Token);
                Console.WriteLine(EnvironmentDiagnostics.Summarize(scope, regionName, message)
                    + " elapsedMs=" + stopwatch.ElapsedMilliseconds);
                this.UpdateSkySnapshot(scope, regionName, message);
            } catch (OperationCanceledException) {
                Console.WriteLine("environment: scope=" + scope + " region="
                    + EnvironmentDiagnostics.SafeName(regionName)
                    + " result=timeout elapsedMs=" + stopwatch.ElapsedMilliseconds);
            } catch (Exception ex) {
                Console.WriteLine("environment: scope=" + scope + " region="
                    + EnvironmentDiagnostics.SafeName(regionName)
                    + " result=error elapsedMs=" + stopwatch.ElapsedMilliseconds
                    + " error=" + ex.GetType().Name + ": " + ex.Message);
            }
        }
        void Grid_CoarseLocationUpdate(object? sender, CoarseLocationUpdateEventArgs e) {
            List<UUID> newEntries = new List<UUID>(e.NewEntries);
            foreach(UUID t in newEntries) {
                Console.WriteLine("Grid_CoarseLocationUpdate:" + e.Simulator.Name + "," + t.ToString());
            }
        }
        void Objects_OnNewAvatar(object? sender, AvatarUpdateEventArgs e)
        {
            //Console.WriteLine("OnNewAvatar:" + e.Avatar.Name);
        }

        void Objects_OnObjectUpdated(object? sender, TerseObjectUpdateEventArgs e)
        {
            if (e.Update.Avatar) {
                Avatar av;
                e.Simulator.ObjectsAvatars.TryGetValue(e.Update.LocalID, out av);
                //Console.WriteLine("OnObjectUpdated:" + av.Name);
            }
        }

        public static Vector3? getTargetPos(MyClient client,string targetName) {
            if (targetName != null) {
                lock(client.Network.Simulators) {
                    //Console.WriteLine(followTarget);
                    foreach(var t in client.Network.Simulators) {
                        Avatar targetAv = t.ObjectsAvatars.Values.FirstOrDefault(avatar => avatar.Name == targetName);
                        if (targetAv != null) {
                            return targetAv.Position;
                        }
                    }
                    return null;
                }
            } else {
                return null;
            }
        }
        private void follow() {
            if (this.followTargetId != UUID.Zero) {
                lock(this.mclient.Network.Simulators) {
                    foreach(var t in this.mclient.Network.Simulators) {
                        // MEMO:Simulatorsは現在いるリージョンを含め十字に5個のリージョンが返ってくる
                        // 対象はUUIDで引く。同名・酷似名の別人へ乗り換えない。
                        Avatar targetAv = t.ObjectsAvatars.Values.FirstOrDefault(avatar => avatar.ID == this.followTargetId);

                        // MEMO:追いかけてる途中でリージョンをまたいた場合と、別のリージョンから呼びかけた場合で挙動が異なる
                        // 追いかけてる途中でリージョンをまたぐと、ターゲットがすべてのSimulatarsから全く見つからなくなる
                        // おそらくアバターのアップデート情報を取得する必要があると思われる
                        // 別のリージョンから呼びかけた場合、別のSimulatorでターゲットアバターが見つかるので、
                        // FIXME: Calculate global distancesを対処すればいいと思われる
                        // 全く別の問題として、アバターが見えない区画設定になっている場所へ移動するとターゲットアバターが見つからなくなる問題があるが、解決方法は多分ない
                        //if (targetAv == null) {
                        //    Console.WriteLine("follow missing:" + targetAv + " in " + t.Name);
                        //}
                        if (targetAv != null) {
                            //Console.WriteLine("Target:" + (double)targetAv.Position.X + "," + (double)targetAv.Position.Y); // 231.68441772460938,118.41368103027344

                            float DISTANCE_BUFFER = 1.0f;
                            float distance = 0.0f;
                            if (t == this.mclient.Network.CurrentSim) {
                                distance = Vector3.Distance(targetAv.Position, mclient.Self.SimPosition);
                                //Console.WriteLine(distance.ToString());
                            } else {
                                // FIXME: Calculate global distances
                                Console.WriteLine("target->" + t.Name + "," + "current->" + this.mclient.Network.CurrentSim.Name);
                            }

                            if (distance > DISTANCE_BUFFER) {
                                uint regionX, regionY;
                                Utils.LongToUInts(t.Handle, out regionX, out regionY);

                                double xTarget = (double)targetAv.Position.X + (double)regionX;
                                double yTarget = (double)targetAv.Position.Y + (double)regionY;
                                double zTarget = targetAv.Position.Z - 2f;
                                //Console.WriteLine("Region:" + regionX + "," + regionY); // 263680,248064 多分そのリージョンの0,0座標
                                //Console.WriteLine("Target:" + (double)targetAv.Position.X + "," + (double)targetAv.Position.Y); // 231.68441772460938,118.41368103027344
                                //Console.WriteLine("AutoPilot:" + xTarget + "," + yTarget);

                                if (zTarget > 0) this.mclient.Self.AutoPilot(xTarget, yTarget, zTarget);
                            } else {
                                // We are in range of the target and moving, stop moving
                                this.mclient.Self.AutoPilotCancel();
                            }
                        }
                    }
                }
            }
        }

        private void AgentDataUpdateHandler(object? sender, PacketReceivedEventArgs e) {
            AgentDataUpdatePacket p = (AgentDataUpdatePacket)e.Packet;
            if (p.AgentData.AgentID == this.mclient.Self.AgentID) {
                activeGroup = Utils.BytesToString(p.AgentData.GroupName) + " ( " + Utils.BytesToString(p.AgentData.GroupTitle) + " )";
                GroupsEvent.Set();
            }
        }

        void Self_ScriptDialog(object? sender, ScriptDialogEventArgs e) {
            // 家具メニューのデバッグ情報は近くのチャットで喋らず、ログにだけ残す。
            // ボタンクリックコマンドに必要な情報はジャーナルで確認できる。
            string mes = "インデックス:ボタン名: ";
            int i=0;
            foreach(var label in e.ButtonLabels) {
                mes += i.ToString() + ":" + label + ",";
                i++;
            }
            Console.WriteLine("script dialog: チャンネル:" + e.Channel.ToString()
                + ",オブジェクトID:" + e.ObjectID + " " + mes
                + " (ボタンクリック チャンネル番号 インデックス ボタン名 オブジェクトID)");
        }

        void Inventory_InventoryObjectOfferd(object? sender, InventoryObjectOfferedEventArgs e) {
            if (!CheckSecurity(SecurityAction.InventoryOffer,
                    e.Offer.FromAgentID, e.Offer.FromAgentName, e.Offer.Message)) {
                e.Accept = false;
                return;
            }
            Console.WriteLine("Accepting InventoryOffer" + e.Offer.FromAgentName + " " + e.Offer.Message);
            e.Accept = true;
            _ = this.mclient.Self.PlayGestureAsync(new UUID("68ca4eb0-4b4d-4dce-39fb-df6f5e08fee9"));
        }

        void Inventory_OnFolderUpdated(object? sender, FolderUpdatedEventArgs e) {
            ItemEvent.Set();
            this.inventorylistcommand.UpdateFolder(e.FolderID);
        }
        void Frind_FrienshipOfferd(object? sender, FriendshipOfferedEventArgs e) {
            if (!CheckSecurity(SecurityAction.FriendRequest, e.AgentID, e.AgentName)) {
                this.mclient.Friends.DeclineFriendship(e.AgentID, e.SessionID);
                return;
            }
            Console.WriteLine("Accepting Friendship:" + e.AgentName);
            this.mclient.Friends.AcceptFriendship(e.AgentID, e.SessionID);
        }

        void Group_GroupInvitation(object?sender, GroupInvitationEventArgs e) {
            Console.WriteLine("GroupInvitation:" + e.FromName + "," + e.Message);
            e.Accept = CheckSecurity(SecurityAction.GroupInvitation, e.AgentID, e.FromName, e.Message);
        }

        public Vector3 getCurrentGlobalPosition() {
            Vector3 pos = this.mclient.Self.SimPosition;
            var sim = this.mclient.Network.CurrentSim;
            if (sim == null) return Vector3.Zero;
            Utils.LongToUInts(sim.Handle, out uint regionX, out uint regionY);
            return new Vector3(regionX + pos.X, regionY + pos.Y, pos.Z);
        }

        private UUID getInventoryUUID(string name, UUID panretFolderUUID/*=this.mclient.Inventory.Store.RootFolder.UUID*/) {
            UUID folderUUID = UUID.Zero;
            List<InventoryBase> contents = this.mclient.Inventory.Store.GetContents(panretFolderUUID);
            if (contents != null) {
                foreach (InventoryBase i in contents) {
                    if (i.Name == name) {
                        folderUUID = i.UUID;
                        Console.WriteLine("Object found:" + name + "," + folderUUID.ToString());
                        return folderUUID;
                        //break;
                    }
                    if (i is InventoryFolder folder) {
                        folderUUID = getInventoryUUID(name, i.UUID);
                        if (folderUUID != UUID.Zero) return folderUUID;
                    }
                }
            } else {
                Console.WriteLine("Objects folder not found");
            }

            return folderUUID;
        }

        private void attach(UUID folderUUID, string itemName) {
            InventoryFolder folder = (InventoryFolder)this.mclient.Inventory.Store[folderUUID];
            List<InventoryBase> contents =  this.FolderContentsSync(folderUUID);
            List<InventoryItem> items = new List<InventoryItem>();
            if (contents == null) {
                Console.WriteLine("Failed to get contents of " + "Objects");
                return;
            }
            foreach (InventoryBase item in contents)
            {
                if (item is InventoryItem inventoryItem) {
                    items.Add(inventoryItem);
                    if (inventoryItem.Name.Contains(itemName)) {
                        this.mclient.Appearance.Attach(inventoryItem, AttachmentPoint.AltLeftEar);
                        Console.WriteLine("attach->" + inventoryItem.Name + "," + inventoryItem.UUID.ToString());
                        break;
                    }
                }
            }
        }

        private void detach(UUID folderUUID, string itemName) {
            InventoryFolder folder = (InventoryFolder)this.mclient.Inventory.Store[folderUUID];
            List<InventoryBase> contents =  this.FolderContentsSync(folderUUID);
            List<InventoryItem> items = new List<InventoryItem>();
            if (contents == null) {
                Console.WriteLine("Failed to get contents of " + "Objects");
                return;
            }
            foreach (InventoryBase item in contents)
            {
                if (item is InventoryItem inventoryItem) {
                    items.Add(inventoryItem);
                    if (inventoryItem.Name.Contains(itemName)) {
                        this.mclient.Appearance.Detach(inventoryItem);
                        Console.WriteLine("detach->" + inventoryItem.Name + "," + inventoryItem.UUID.ToString());
                        break;
                    }
                }
            }
        }

        private void allDetach(UUID folderUUID) {
            InventoryFolder folder = (InventoryFolder)this.mclient.Inventory.Store[folderUUID];
            List<InventoryBase> contents =  this.FolderContentsSync(folderUUID);
            List<InventoryItem> items = new List<InventoryItem>();
            if (contents == null) {
                Console.WriteLine("Failed to get contents of " + "Objects");
                return;
            }
            foreach (InventoryBase item in contents)
            {
                if (item is InventoryItem inventoryItem) {
                    items.Add(inventoryItem);
                    this.mclient.Appearance.Detach(inventoryItem);
                }
            }
        }
    }
}
