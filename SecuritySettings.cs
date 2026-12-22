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

    // security.json の読み込み (mtime で再読み込み)。
    // 無ければ既定値、壊れていたら前の設定を保持する
    // (初回から壊れている場合は安全な既定値のまま)。
    public class SecuritySettingsStore {
        private readonly string path;
        private DateTime loadedAt = DateTime.MinValue;
        private SecuritySettings current = new SecuritySettings();

        public SecuritySettingsStore(string path) { this.path = path; }

        public SecuritySettings Current {
            get {
                try {
                    if (File.Exists(this.path)) {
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
