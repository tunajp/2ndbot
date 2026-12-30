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
        public JsonElement? Intents { get; set; }
        private readonly Dictionary<string, SecurityTier> intentOverrides = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> invalidIntentOverrides = new(StringComparer.OrdinalIgnoreCase);

        // 拒否したときに相手へIMで一言返すか。既定は返す。
        // 判定基準 (friends.json 等) は文面に含めない。
        public bool? ReplyOnDeny { get; set; }

        public bool ReplyOnDenyEnabled => this.ReplyOnDeny ?? true;

        // 同じ相手への返信間隔の下限 (秒)。既定10秒、0で無効。
        // ボット同士の即レス往復でAPI枠を食い潰さないための歯止め。
        public int? ReplyIntervalSeconds { get; set; }

        // 負値は「無効化 (0)」ではなく既定値へ倒す (issue #200)。
        // 書き間違いで歯止めが外れないようにする。0は明示的な無効。
        public int ReplyIntervalSecondsValue =>
            this.ReplyIntervalSeconds is int v && v >= 0
                ? v : ReplyRateLimiter.DefaultIntervalSeconds;

        // 1日あたりの会話返信API呼び出し上限。既定400回、0で無効。
        // JST日付でリセットされる。
        public int? DailyApiLimit { get; set; }

        public int DailyApiLimitValue =>
            this.DailyApiLimit is int v && v >= 0
                ? v : ReplyRateLimiter.DefaultDailyApiLimit;

        // 会話意図の同一相手クールダウン (秒)。既定60、0で無効。
        // 姿勢系 (座る・立つ) は座り直し等の訂正依頼が続くため
        // 別枠で既定15。仲いい人は半分、オーナーは免除。
        // 負値は安全側の既定へ倒す。
        public const int DefaultIntentCooldownSeconds = 60;
        public const int DefaultPostureCooldownSeconds = 15;
        public int? IntentCooldownSeconds { get; set; }
        public int? PostureCooldownSeconds { get; set; }

        public int IntentCooldownSecondsValue =>
            this.IntentCooldownSeconds is int v && v >= 0
                ? Math.Min(v, 3600) : DefaultIntentCooldownSeconds;

        public int PostureCooldownSecondsValue =>
            this.PostureCooldownSeconds is int v && v >= 0
                ? Math.Min(v, 3600) : DefaultPostureCooldownSeconds;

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

        internal SecurityTier MinimumFor(IntentDefinition entry) {
            string kind = IntentCatalog.PolicyKey(entry.Kind);
            string tier = entry.Tier switch {
                IntentTier.L0 => "l0",
                IntentTier.L1 => "l1",
                IntentTier.L2 => "l2",
                IntentTier.L2Plus => "l2plus",
                _ => "l3"
            };
            if (this.invalidIntentOverrides.Contains(kind)) return entry.Minimum;
            if (this.intentOverrides.TryGetValue(kind, out var individual)) return individual;
            if (kind is "gal_on" or "gal_off") {
                if (this.invalidIntentOverrides.Contains("galmojiCommand")) return entry.Minimum;
                if (this.intentOverrides.TryGetValue("galmojiCommand", out var galmoji)) return galmoji;
            }
            if (this.invalidIntentOverrides.Contains(tier)) return entry.Minimum;
            return this.intentOverrides.TryGetValue(tier, out var group) ? group : entry.Minimum;
        }

        internal static SecuritySettings FromJson(string json) {
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            // null は壊れたファイル扱い。既定値へ置き換えると
            // 前の設定で絞っていた権限が緩むため (issue #195)
            var settings = JsonSerializer.Deserialize<SecuritySettings>(json, options)
                ?? throw new InvalidDataException("security.json is null");
            if (settings.Intents is not JsonElement intents || intents.ValueKind == JsonValueKind.Null)
                return settings;
            if (intents.ValueKind != JsonValueKind.Object) {
                Console.WriteLine("security: intent override ignored reason=invalid-section");
                return settings;
            }
            foreach (var item in intents.EnumerateObject()) {
                string key = item.Name;
                var definition = IntentCatalog.Find(key);
                bool group = key.Equals("l0", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("l1", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("l2", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("l2plus", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("l3", StringComparison.OrdinalIgnoreCase);
                if (!group && definition == null) {
                    Console.WriteLine("security: intent override ignored reason=unknown-kind");
                    continue;
                }
                key = IntentCatalog.PolicyKey(key);
                if (item.Value.ValueKind != JsonValueKind.String
                        || !TryMinimum(item.Value.GetString(), out var minimum)) {
                    settings.invalidIntentOverrides.Add(key);
                    settings.intentOverrides.Remove(key);
                    Console.WriteLine("security: intent override ignored reason=invalid-value");
                    continue;
                }
                bool hardLimit = definition?.Tier is IntentTier.L2Plus or IntentTier.L3
                    || key.Equals("l2plus", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("l3", StringComparison.OrdinalIgnoreCase);
                if (hardLimit && minimum != SecurityTier.Owner) {
                    settings.invalidIntentOverrides.Add(key);
                    settings.intentOverrides.Remove(key);
                    Console.WriteLine("security: intent override ignored reason=hard-limit");
                    continue;
                }
                settings.invalidIntentOverrides.Remove(key);
                settings.intentOverrides[key] = minimum;
                Console.WriteLine("security: intent override kind=" + (definition?.Kind ?? key.ToLowerInvariant())
                    + " minimum=" + minimum.ToString().ToLowerInvariant());
            }
            return settings;
        }

        private static bool TryMinimum(string? value, out SecurityTier result) {
            switch (value?.Trim().ToLowerInvariant()) {
                case "other": result = SecurityTier.Other; return true;
                case "friend": result = SecurityTier.Friend; return true;
                case "owner": result = SecurityTier.Owner; return true;
                default: result = default; return false;
            }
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
        private readonly ConfigReloadGate reloadGate = new ConfigReloadGate();
        private SecuritySettings current = new SecuritySettings();
        private bool warnedMissingConfig = false;
        // 一度でも読めたか。読めた後に消えたら前設定を保持する (issue #200)。
        private bool everLoaded = false;

        public SecuritySettingsStore(string path) { this.path = path; }

        public SecuritySettings Current {
            get {
                DateTime mtime = DateTime.MinValue;
                long size = -1;
                try {
                    var stat = ConfigReloadGate.Stat(this.path);
                    if (stat == null) {
                        // 読めた後に消えたら前設定を保持する (issue #200)。
                        // 削除・権限喪失で絞っていた権限が緩まないようにし、
                        // 削除の反映は再起動時にする。
                        if (!this.everLoaded)
                            this.current = new SecuritySettings();
                        this.reloadGate.Reset();
                        if (!this.warnedMissingConfig) {
                            this.warnedMissingConfig = true;
                            Console.WriteLine(this.everLoaded
                                ? "security: WARNING security.json disappeared, keeping previous settings until restart"
                                : "security: WARNING security.json not found, using safe defaults");
                        }
                    } else {
                        this.warnedMissingConfig = false;
                        (mtime, size) = stat.Value;
                        if (this.reloadGate.ShouldAttempt(mtime, size, DateTime.UtcNow)) {
                            this.current = SecuritySettings.FromJson(
                                File.ReadAllText(this.path));
                            this.everLoaded = true;
                            this.reloadGate.Succeeded(mtime, size);
                            Console.WriteLine("security: config loaded from "
                                + Path.GetFileName(this.path));
                        }
                    }
                } catch (Exception e) {
                    // 壊れたまま呼ばれるたびに例外ログを連打しない (issue #195)
                    if (this.reloadGate.Failed(mtime, size, DateTime.UtcNow))
                        Console.WriteLine("security.json: " + e.GetType().Name);
                }
                return this.current;
            }
        }
    }
}
