using System.Text.Json;

namespace SecondBot.Client {
    // 自動受諾の項目。知らない相手からの要求を無条件に受けると、
    // 誘拐 (テレポート) や危険なオブジェクト受信の入口になるため、
    // 相手区分ごとに可否を設定できるようにする。
    public enum SecurityAction {
        FriendRequest,      // フレンド要求
        TeleportRequest,    // テレポート要求 (lure)
        InventoryOffer,     // インベントリ受信 (オブジェクト/ノートカード等)
        GroupInvitation,    // グループ招待
    }

    // 相手区分。オーナーは緊急回避のため常に全部可能 (設定でOFFにできない)。
    public enum SecurityTier {
        Owner,
        Friend,   // friends.json の仲いい人 (UUID照合)
        Other,
    }

    // security.json の内容。書かれていない項目は既定値のまま。
    // 既定値は安全側: 仲いい人は全部可、それ以外は全部不可。
    public class SecuritySettings {
        public class TierSettings {
            public bool? FriendRequest { get; set; }
            public bool? TeleportRequest { get; set; }
            public bool? InventoryOffer { get; set; }
            public bool? GroupInvitation { get; set; }

            internal bool? Get(SecurityAction action) => action switch {
                SecurityAction.FriendRequest => this.FriendRequest,
                SecurityAction.TeleportRequest => this.TeleportRequest,
                SecurityAction.InventoryOffer => this.InventoryOffer,
                SecurityAction.GroupInvitation => this.GroupInvitation,
                _ => null,
            };
        }

        public TierSettings? Friends { get; set; }
        public TierSettings? Others { get; set; }

        // 拒否したときに相手へIMで一言返すか。既定は返す。
        // 判定基準 (friends.json 等) は文面に含めない。
        public bool? ReplyOnDeny { get; set; }

        public bool ReplyOnDenyEnabled => this.ReplyOnDeny ?? true;

        // 同じ相手への返信間隔の下限 (秒)。既定10秒、0で無効。
        // ボット同士の即レス往復でAPI枠を食い潰さないための歯止め。
        public int? ReplyIntervalSeconds { get; set; }

        public int ReplyIntervalSecondsValue =>
            Math.Max(0, this.ReplyIntervalSeconds
                ?? ReplyRateLimiter.DefaultIntervalSeconds);

        // 1日あたりの会話返信API呼び出し上限。既定400回、0で無効。
        // JST日付でリセットされる。
        public int? DailyApiLimit { get; set; }

        public int DailyApiLimitValue =>
            Math.Max(0, this.DailyApiLimit
                ?? ReplyRateLimiter.DefaultDailyApiLimit);

        internal static bool DefaultAllowed(SecurityTier tier, SecurityAction action) =>
            tier switch {
                SecurityTier.Owner => true,
                SecurityTier.Friend => true,
                _ => false,
            };

        public bool IsAllowed(SecurityTier tier, SecurityAction action) {
            if (tier == SecurityTier.Owner) return true;
            var tierSettings = tier == SecurityTier.Friend ? this.Friends : this.Others;
            return tierSettings?.Get(action) ?? DefaultAllowed(tier, action);
        }

        internal static SecuritySettings FromJson(string json) {
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            return JsonSerializer.Deserialize<SecuritySettings>(json, options)
                ?? new SecuritySettings();
        }
    }

    // 拒否返信の連投対策。同じ相手への一言は一定時間に1回まで
    // (項目を問わず共通)。要求を連投されても返信は連投しない。
    public class SecurityDenyReplyLimiter {
        public static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(10);

        private readonly TimeSpan interval;
        private readonly Dictionary<string, DateTime> lastReplyAt = new();
        private readonly object gate = new();

        public SecurityDenyReplyLimiter(TimeSpan? interval = null) {
            this.interval = interval ?? DefaultInterval;
        }

        // 返してよければ記録して true、抑制するなら false。
        public bool TryAcquire(string key, DateTime now) {
            lock (this.gate) {
                if (this.lastReplyAt.TryGetValue(key, out DateTime last)
                        && now - last < this.interval) {
                    return false;
                }
                this.lastReplyAt[key] = now;
                // 古い記録は掃除して無限に増やさない。
                if (this.lastReplyAt.Count > 256) {
                    var stale = this.lastReplyAt
                        .Where(kv => now - kv.Value >= this.interval)
                        .Select(kv => kv.Key).ToList();
                    foreach (string k in stale) this.lastReplyAt.Remove(k);
                }
                return true;
            }
        }
    }

    // security.json の読み込み (mtime で再読み込み)。
    // 無ければ既定値、壊れていたら前の設定を保持する
    // (初回から壊れている場合は安全な既定値のまま)。
    public class SecuritySettingsStore {
        private readonly string path;
        private DateTime loadedAt = DateTime.MinValue;
        private SecuritySettings current = new SecuritySettings();
        private bool warnedMissingConfig = false;

        public SecuritySettingsStore(string path) { this.path = path; }

        public SecuritySettings Current {
            get {
                try {
                    if (!File.Exists(this.path)) {
                        // 無ければ安全な既定値で動くが、運用者が置いた設定が
                        // デプロイで消えた場合も同じ見た目になるため1回だけ警告する。
                        if (!this.warnedMissingConfig) {
                            this.warnedMissingConfig = true;
                            Console.WriteLine("security: WARNING security.json not found, using safe defaults");
                        }
                    } else {
                        this.warnedMissingConfig = false;
                        var mtime = File.GetLastWriteTimeUtc(this.path);
                        if (mtime > this.loadedAt) {
                            this.current = SecuritySettings.FromJson(
                                File.ReadAllText(this.path));
                            this.loadedAt = mtime;
                            Console.WriteLine("security: config loaded from "
                                + Path.GetFileName(this.path));
                        }
                    }
                } catch (Exception e) {
                    Console.WriteLine("security.json: " + e.Message);
                }
                return this.current;
            }
        }
    }
}
