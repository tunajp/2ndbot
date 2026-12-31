using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SecondBot.Client {
    // 再起動で忘れると困る「頼まれた状態」と「1回だけ/間隔の歯止め」を
    // まとめて永続化する (issue #213 の棚卸し)。
    //
    // 保存するもの: 巡回停止・手動移動後の巡回抑制・巡回テレポ失敗の
    // 抑制、ランダム発言/ギャル文字/手動チャットモード、追従対象
    // (12時間期限)・明示うろうろ・手動グループ、季節挨拶済み
    // (salt付きハッシュ)、眠気/空の一言の最終時刻、直近話題
    // (公開記事、2時間)、流した記事リンクのハッシュ、最終ランダム
    // 発言時刻、オブジェクト作成時刻、ログイン失敗の起点と回数、
    // 返信ストリーク (salt付きハッシュ、10分失効)。
    //
    // 保存しないもの: 確認待ち・聞き返し保留 (90秒、本文含む。
    // 復活すると古い肯定で実行しかねない)、ボイス履歴 (話者匿名)、
    // 周囲チャット履歴、意図クールダウン等の短窓、姿勢保持
    // (座位が続く保証がない)。
    //
    // 形は memory/runtime-state.json、権限600、原子的書き込み。
    // 壊れたら退避して既定値から始め、退避できない間は保存を止める
    // (issue #191 の作法)。保存失敗でも会話・移動は止めない。
    // 未来時刻・範囲外の値は読み込み時に捨てる/丸める。
    public class RuntimeStateData {
        public string SavedAtUtc { get; set; } = "";
        public bool PatrolPaused { get; set; }
        public string PatrolSuspendUntilUtc { get; set; } = "";
        public string PatrolFailedPlace { get; set; } = "";
        public int PatrolFailCount { get; set; }
        public string PatrolNextRetryUtc { get; set; } = "";
        public bool? RandomChat { get; set; }
        public bool GalMoji { get; set; }
        public string ChatModeManual { get; set; } = ""; // all / nominate / ""
        public string ChatModeManualUntilUtc { get; set; } = "";
        public string FollowTargetId { get; set; } = "";
        public string FollowUntilUtc { get; set; } = "";
        public bool ExplicitLoiter { get; set; }
        public string ManualGroupId { get; set; } = "";
        public int SeasonalYear { get; set; }
        public List<string> SeasonalGreeted { get; set; } = new();
        public string SleepyLastUtc { get; set; } = "";
        public string SkyLastUtc { get; set; } = "";
        public string TopicTitle { get; set; } = "";
        public string TopicLink { get; set; } = "";
        public string TopicSource { get; set; } = "";
        public string TopicLanguage { get; set; } = "";
        public string TopicOfferedAtUtc { get; set; } = "";
        public List<string> PostedLinkHashes { get; set; } = new();
        public string LastRandomSpeechUtc { get; set; } = "";
        public List<string> BuildTimesUtc { get; set; } = new();
        public string FirstLoginFailureUtc { get; set; } = "";
        public int LoginFailureCount { get; set; }
        public List<ReplyStreakEntry> ReplyStreaks { get; set; } = new();
    }

    public class ReplyStreakEntry {
        public string KeyHash { get; set; } = "";
        public string LastReplyAtUtc { get; set; } = "";
        public int Streak { get; set; }
    }

    public class RuntimeStateStore {
        private readonly object gate = new();
        private readonly string? path;
        private readonly string? saltPath;
        private string? salt;
        private RuntimeStateData data = new();
        private bool saveBlocked;
        private readonly TimeSpan clockOffset;
        private DateTime NowUtc() => DateTime.UtcNow + this.clockOffset;
        private DateTime blockedMtime = DateTime.MinValue;
        private string? blockedHash;

        public RuntimeStateStore(string? memoryDirectory)
            : this(memoryDirectory, DateTime.UtcNow) { }

        internal RuntimeStateStore(string? memoryDirectory, DateTime nowUtc) {
            this.clockOffset = nowUtc - DateTime.UtcNow;
            if (memoryDirectory == null) {
                this.path = null;
                this.saltPath = null;
                return;
            }
            this.path = Path.Combine(memoryDirectory, "runtime-state.json");
            this.saltPath = Path.Combine(memoryDirectory, "runtime-state.salt");
            this.Load(nowUtc);
        }

        public RuntimeStateData Snapshot() {
            lock (this.gate) {
                return JsonSerializer.Deserialize<RuntimeStateData>(
                    JsonSerializer.Serialize(this.data)) ?? new RuntimeStateData();
            }
        }

        public void Update(Action<RuntimeStateData> change) {
            lock (this.gate) {
                change(this.data);
                this.SaveLocked(this.NowUtc());
            }
        }

        // 相手キーをそのまま保存しないための salt 付きハッシュ。
        public string HashKey(string value) {
            lock (this.gate) {
                this.EnsureSaltLocked();
                string material = (this.salt ?? "") + "\n" + (value ?? "");
                return Convert.ToHexString(
                    SHA256.HashData(Encoding.UTF8.GetBytes(material)))
                    .ToLowerInvariant();
            }
        }

        public static string HashLink(string link) =>
            Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes(link ?? ""))).ToLowerInvariant();

        internal static DateTime? ParseUtc(string? text, DateTime nowUtc,
                bool allowFuture = false) {
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (!DateTime.TryParse(text, null,
                    System.Globalization.DateTimeStyles.RoundtripKind,
                    out var parsed)) return null;
            var utc = parsed.Kind == DateTimeKind.Utc
                ? parsed : parsed.ToUniversalTime();
            // 未来時刻は時計の巻き戻り・改ざんとして捨てる
            // (期限系は allowFuture で上限つきで受ける)。
            if (!allowFuture && utc > nowUtc.AddMinutes(5)) return null;
            if (allowFuture && utc > nowUtc.AddDays(2)) return null;
            if (utc < nowUtc.AddDays(-400)) return null;
            return utc;
        }

        internal static string FormatUtc(DateTime utc) =>
            utc.ToUniversalTime().ToString("o");

        private void Load(DateTime nowUtc) {
            if (this.path == null || !File.Exists(this.path)) return;
            try {
                var loaded = CorruptJsonGuard.LoadWithRetry<RuntimeStateData>(
                    this.path, d => IsValid(d, nowUtc), "SavedAtUtc");
                this.data = Sanitize(loaded, nowUtc);
                var parts = new List<string>();
                if (this.data.PatrolPaused) parts.Add("patrol-paused");
                if (this.data.RandomChat == false) parts.Add("random-off");
                if (this.data.GalMoji) parts.Add("galmoji");
                if (this.data.ExplicitLoiter) parts.Add("explicit-loiter");
                if (this.data.FollowTargetId.Length > 0) parts.Add("follow");
                if (this.data.ManualGroupId.Length > 0) parts.Add("manual-group");
                if (parts.Count > 0)
                    Console.WriteLine("runtime state: restored "
                        + string.Join(",", parts));
            } catch (Exception e) {
                Console.WriteLine("runtime state: WARNING file is corrupt"
                    + " reason=" + e.GetType().Name + ", starting from defaults");
                if (!CorruptJsonGuard.TryQuarantine(
                        this.path, "RuntimeState", e.GetType().Name)) {
                    this.saveBlocked = true;
                    try {
                        this.blockedMtime = File.GetLastWriteTimeUtc(this.path);
                    } catch {
                        this.blockedMtime = DateTime.MinValue;
                    }
                    this.blockedHash = CorruptJsonGuard.FileHash(this.path);
                }
            }
        }

        private static bool IsValid(RuntimeStateData d, DateTime nowUtc) {
            if (d == null) return false;
            if (ParseUtc(d.SavedAtUtc, nowUtc) == null
                    && d.SavedAtUtc.Length > 0) return false;
            if (d.PatrolFailCount is < 0 or > 100) return false;
            if (d.LoginFailureCount is < 0 or > 100000) return false;
            if (d.SeasonalYear is < 0 or > 9999) return false;
            if ((d.SeasonalGreeted?.Count ?? 0) > 5000) return false;
            if ((d.PostedLinkHashes?.Count ?? 0) > 500) return false;
            if ((d.BuildTimesUtc?.Count ?? 0) > 100) return false;
            if ((d.ReplyStreaks?.Count ?? 0) > 1000) return false;
            return true;
        }

        private static RuntimeStateData Sanitize(
                RuntimeStateData d, DateTime nowUtc) {
            string KeepTime(string text, bool future = false) {
                var parsed = ParseUtc(text, nowUtc, future);
                return parsed == null ? "" : FormatUtc(parsed.Value);
            }
            d.SavedAtUtc = KeepTime(d.SavedAtUtc);
            d.PatrolSuspendUntilUtc = KeepTime(d.PatrolSuspendUntilUtc, true);
            d.PatrolNextRetryUtc = KeepTime(d.PatrolNextRetryUtc, true);
            d.PatrolFailedPlace = (d.PatrolFailedPlace ?? "").Trim();
            if (d.PatrolFailedPlace.Length > 128)
                d.PatrolFailedPlace = d.PatrolFailedPlace.Substring(0, 128);
            d.ChatModeManual = d.ChatModeManual is "all" or "nominate"
                ? d.ChatModeManual : "";
            d.ChatModeManualUntilUtc = KeepTime(d.ChatModeManualUntilUtc, true);
            if (d.ChatModeManualUntilUtc.Length == 0) d.ChatModeManual = "";
            // 追従は12時間で失効させる (永久に追い続けない)。
            d.FollowUntilUtc = KeepTime(d.FollowUntilUtc, true);
            if (!Guid.TryParse(d.FollowTargetId, out var follow)
                    || follow == Guid.Empty
                    || ParseUtc(d.FollowUntilUtc, nowUtc, true) is not DateTime fu
                    || fu <= nowUtc) {
                d.FollowTargetId = "";
                d.FollowUntilUtc = "";
            }
            if (!Guid.TryParse(d.ManualGroupId, out var group)
                    || group == Guid.Empty) d.ManualGroupId = "";
            d.SeasonalGreeted = (d.SeasonalGreeted ?? new())
                .Where(s => s != null && s.Length is > 0 and <= 200)
                .Distinct().Take(5000).ToList();
            d.SleepyLastUtc = KeepTime(d.SleepyLastUtc);
            d.SkyLastUtc = KeepTime(d.SkyLastUtc);
            d.TopicTitle = (d.TopicTitle ?? "").Trim();
            if (d.TopicTitle.Length > 300)
                d.TopicTitle = d.TopicTitle.Substring(0, 300);
            d.TopicLink = (d.TopicLink ?? "").Trim();
            if (d.TopicLink.Length > 2048
                    || !(d.TopicLink.StartsWith("http://")
                        || d.TopicLink.StartsWith("https://"))) {
                d.TopicTitle = "";
                d.TopicLink = "";
                d.TopicSource = "";
                d.TopicOfferedAtUtc = "";
            }
            d.TopicSource = (d.TopicSource ?? "").Trim();
            if (d.TopicSource.Length > 128)
                d.TopicSource = d.TopicSource.Substring(0, 128);
            d.TopicLanguage = d.TopicLanguage is "ja" or "en"
                ? d.TopicLanguage : "ja";
            d.TopicOfferedAtUtc = KeepTime(d.TopicOfferedAtUtc);
            if (ParseUtc(d.TopicOfferedAtUtc, nowUtc) is not DateTime offered
                    || nowUtc - offered > TimeSpan.FromHours(2)) {
                d.TopicTitle = "";
                d.TopicLink = "";
                d.TopicSource = "";
                d.TopicOfferedAtUtc = "";
            }
            d.PostedLinkHashes = (d.PostedLinkHashes ?? new())
                .Where(s => s != null && s.Length == 64)
                .Distinct().TakeLast(100).ToList();
            d.LastRandomSpeechUtc = KeepTime(d.LastRandomSpeechUtc);
            d.BuildTimesUtc = (d.BuildTimesUtc ?? new())
                .Select(t => KeepTime(t)).Where(t => t.Length > 0)
                .Where(t => nowUtc - ParseUtc(t, nowUtc)!.Value
                    <= TimeSpan.FromMinutes(30))
                .TakeLast(3).ToList();
            d.FirstLoginFailureUtc = KeepTime(d.FirstLoginFailureUtc);
            if (d.FirstLoginFailureUtc.Length == 0) d.LoginFailureCount = 0;
            d.ReplyStreaks = (d.ReplyStreaks ?? new())
                .Where(e => e != null && e.KeyHash != null
                    && e.KeyHash.Length == 64
                    && e.Streak is >= 0 and <= 20
                    && ParseUtc(e.LastReplyAtUtc, nowUtc) is DateTime last
                    && nowUtc - last <= TimeSpan.FromMinutes(10))
                .Take(1000).ToList();
            return d;
        }

        private void EnsureSaltLocked() {
            if (this.salt != null || this.saltPath == null) return;
            try {
                if (File.Exists(this.saltPath)) {
                    string existing = File.ReadAllText(this.saltPath).Trim();
                    if (existing.Length >= 32) {
                        this.salt = existing;
                        return;
                    }
                }
                this.salt = Convert.ToHexString(
                    RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
                string tmp = this.saltPath + ".tmp";
                File.WriteAllText(tmp, this.salt);
                SetPrivate(tmp);
                File.Move(tmp, this.saltPath, true);
                SetPrivate(this.saltPath);
            } catch {
                // saltが作れなくてもハッシュ自体は続ける
                // (このプロセス内では一貫する)。
                this.salt ??= Convert.ToHexString(
                    RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            }
        }

        private void SaveLocked(DateTime nowUtc) {
            if (this.path == null) return;
            if (this.saveBlocked) {
                // ファイルが直されるか消えたら保存を再開する。
                bool changed;
                try {
                    changed = !File.Exists(this.path)
                        || File.GetLastWriteTimeUtc(this.path) != this.blockedMtime
                        || CorruptJsonGuard.FileHash(this.path) != this.blockedHash;
                } catch {
                    changed = false;
                }
                if (!changed) return;
                this.saveBlocked = false;
            }
            try {
                this.data = Sanitize(this.data, nowUtc);
                this.data.SavedAtUtc = FormatUtc(nowUtc);
                string json = JsonSerializer.Serialize(this.data,
                    new JsonSerializerOptions { WriteIndented = true });
                string tmp = this.path + ".tmp";
                File.WriteAllText(tmp, json);
                SetPrivate(tmp);
                File.Move(tmp, this.path, true);
                SetPrivate(this.path);
            } catch (Exception e) {
                Console.WriteLine("runtime state: save failed reason="
                    + e.GetType().Name);
            }
        }

        private static void SetPrivate(string path) {
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) {
                try {
                    File.SetUnixFileMode(path,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite);
                } catch {
                }
            }
        }
    }
}
