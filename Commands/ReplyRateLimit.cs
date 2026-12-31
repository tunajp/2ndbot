using System.Text.Json;

namespace SecondBot.Client {
    // ボット同士の無限会話でAPI枠を食い潰さないための歯止め (issue #138)。
    //
    // - 同じ相手への返信間隔に下限を設ける (既定10秒、security.json の
    //   replyIntervalSeconds で変更可、0で無効)。間隔内の連投は最後の1件だけに
    //   遅らせて返す (呼び出し側で古い保留をキャンセルする)。
    // - 相手がこちらの返信直後に即レスする往復が続くと、間隔を倍々に伸ばす
    //   (上限5分)。人間が考えて返す普通の会話 (返信から30秒以上空く) では
    //   伸びず、むしろ1段ずつ戻る。10分空けばリセット。
    // - 1日あたりの会話返信API呼び出しに上限を設ける (既定400回、
    //   security.json の dailyApiLimit で変更可、0で無効)。JST日付でリセット。
    //   数えるのは返信生成の呼び出し1回分 (skip判定を含む)。モデル
    //   フォールバックの再試行や記憶要約の内部呼び出しは数えない。
    // - 日次カウントは再起動・デプロイで0へ戻らないよう、JST日付と
    //   回数だけをBOTフォルダの memory/api-usage.json へ永続化する
    //   (issue #213)。個人名・UUID・会話内容は保存しない。数えるたびに
    //   保存するので、再起動で巻き戻る分はない (既定400回/日なら
    //   I/O負荷は無視できる)。保存に失敗しても会話は止めず、メモリ上の
    //   値で上限判定を続けて次回保存で追いつく。運用者が停止中に
    //   ファイルを消すのは意図的なリセットとして扱い、稼働中の削除は
    //   次回保存でメモリ上の値から作り直す (上限回避にはならない)。
    //   同じBOTフォルダを複数プロセスで共有する運用は対象外
    //   (プロセス内ロックと原子的書き込みで守るのは1プロセス内)。
    public class ReplyRateLimiter {
        public const int DefaultIntervalSeconds = 10;
        public const int DefaultDailyApiLimit = 400;
        public const int MaxIntervalSeconds = 300;
        private const int ResetAfterSeconds = 600;
        // 保存値の検証上限。異常値 (負数・巨大値) は壊れた扱いにする。
        internal const int MaxPersistedCount = 1000000;

        private class PartnerState {
            public DateTime LastReplyAt;
            public int Streak;
        }

        // memory/api-usage.json の形。日付と回数だけを持つ。
        internal class ApiUsageFile {
            public string DateJst { get; set; } = "";
            public int Count { get; set; }
        }

        private readonly Dictionary<string, PartnerState> partners = new();
        private readonly object gate = new();
        private readonly RuntimeStateStore? runtimeState;
        private readonly string? usagePath;
        private DateOnly dailyDate;
        private int dailyCount;
        // 壊れたファイルの退避に失敗した間は保存を止める (issue #191 の作法)。
        // ファイルが直されるか消えれば次の保存で解除する。
        private bool saveBlocked = false;
        private DateTime blockedMtime = DateTime.MinValue;
        private string? blockedHash = null;
        private int consecutiveSaveFailures = 0;

        public readonly record struct Plan(
            bool DailyLimitReached, TimeSpan Delay, int Streak, TimeSpan Interval);

        // usagePath が null なら永続化なし (メモリのみ)。
        public ReplyRateLimiter(string? usagePath = null,
                RuntimeStateStore? runtimeState = null)
            : this(usagePath, DateTime.UtcNow, runtimeState) { }

        internal ReplyRateLimiter(string? usagePath, DateTime nowUtc,
                RuntimeStateStore? runtimeState = null) {
            this.usagePath = usagePath;
            this.runtimeState = runtimeState;
            // 相手別ストリークも再起動で初期値に戻らないよう、
            // salt付きハッシュキーで引き継ぐ (10分失効、issue #213)。
            if (runtimeState != null) {
                foreach (var entry in runtimeState.Snapshot().ReplyStreaks) {
                    if (RuntimeStateStore.ParseUtc(
                            entry.LastReplyAtUtc, nowUtc) is DateTime last) {
                        this.partners[entry.KeyHash] = new PartnerState {
                            LastReplyAt = last, Streak = entry.Streak };
                    }
                }
            }
            // 保存分が無い間は最小日付にしておき、最初の判定時刻の
            // 日付で始める (コンストラクタの実時刻で固定すると、
            // 判定時刻がそれより前の場合に日付切り替えが効かない)。
            this.dailyDate = DateOnly.MinValue;
            if (usagePath != null) this.LoadPersisted(nowUtc);
        }

        private static DateOnly JstDate(DateTime nowUtc) =>
            DateOnly.FromDateTime(nowUtc.AddHours(9));

        private void RollDaily(DateTime nowUtc) {
            var today = JstDate(nowUtc);
            // 日付が進んだときだけリセットする。保存分が未来の日付
            // (時計の巻き戻り等) のときはカウントを保ち、その日付に
            // 追いつくまで巻き戻さない (安全側、issue #213)。
            if (today > this.dailyDate) {
                this.dailyDate = today;
                this.dailyCount = 0;
            }
        }

        private static bool IsValidUsage(ApiUsageFile file) =>
            file.Count is >= 0 and <= MaxPersistedCount
            && DateOnly.TryParseExact(file.DateJst, "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _);

        private ApiUsageFile LoadUsageFile() =>
            CorruptJsonGuard.LoadWithRetry<ApiUsageFile>(
                this.usagePath!, IsValidUsage, "DateJst");

        // 起動時に保存分を引き継ぐ。同じ日 (または未来日付) の分だけ
        // 採用し、前日以前は破棄する。壊れていたら退避して0から始め、
        // 退避できなければ保存停止にする。診断ログは日付と回数だけ。
        private void LoadPersisted(DateTime nowUtc) {
            if (!File.Exists(this.usagePath)) return;
            var today = JstDate(nowUtc);
            try {
                var loaded = this.LoadUsageFile();
                var loadedDate = DateOnly.ParseExact(loaded.DateJst,
                    "yyyy-MM-dd",
                    System.Globalization.CultureInfo.InvariantCulture);
                if (loadedDate < today) {
                    if (loaded.Count > 0)
                        Console.WriteLine("rate limit: daily api usage"
                            + " discarded date=" + loaded.DateJst
                            + " count=" + loaded.Count);
                    return;
                }
                this.dailyDate = loadedDate;
                this.dailyCount = loaded.Count;
                Console.WriteLine("rate limit: daily api usage restored"
                    + " date=" + loaded.DateJst
                    + " count=" + loaded.Count
                    + (loadedDate > JstDate(nowUtc)
                        ? " (future date, keeping count)" : ""));
            } catch (Exception e) {
                Console.WriteLine("rate limit: WARNING daily api usage"
                    + " file is corrupt reason=" + e.GetType().Name
                    + ", starting from 0");
                if (!CorruptJsonGuard.TryQuarantine(
                        this.usagePath!, "ApiUsage", e.GetType().Name)) {
                    this.saveBlocked = true;
                    try {
                        this.blockedMtime =
                            File.GetLastWriteTimeUtc(this.usagePath!);
                    } catch {
                        this.blockedMtime = DateTime.MinValue;
                    }
                    this.blockedHash =
                        CorruptJsonGuard.FileHash(this.usagePath!);
                }
            }
        }

        // 日次カウントを1つ進めて保存する。gate 保持中に呼ぶこと。
        private void CountDailyLocked() {
            this.dailyCount++;
            this.SaveLocked();
        }

        // 保存停止中なら、ファイルが消えた・直された場合だけ解除する。
        // 直された保存分はメモリ上の値と合流し、巻き戻らないよう
        // 同じ日なら大きい方を採る。解除できたら true。
        private bool TryUnblockLocked() {
            if (!File.Exists(this.usagePath)) {
                this.saveBlocked = false;
                this.blockedHash = null;
                return true;
            }
            DateTime current;
            try {
                current = File.GetLastWriteTimeUtc(this.usagePath!);
            } catch {
                return false;
            }
            if (current == this.blockedMtime
                    && CorruptJsonGuard.FileHash(this.usagePath!)
                        == this.blockedHash)
                return false;
            try {
                var loaded = this.LoadUsageFile();
                var loadedDate = DateOnly.ParseExact(loaded.DateJst,
                    "yyyy-MM-dd",
                    System.Globalization.CultureInfo.InvariantCulture);
                if (loadedDate > this.dailyDate) {
                    this.dailyDate = loadedDate;
                    this.dailyCount = loaded.Count;
                } else if (loadedDate == this.dailyDate) {
                    this.dailyCount = Math.Max(
                        this.dailyCount, loaded.Count);
                }
                this.saveBlocked = false;
                this.blockedHash = null;
                return true;
            } catch (Exception e) {
                if (CorruptJsonGuard.TryQuarantine(
                        this.usagePath!, "ApiUsage", e.GetType().Name)) {
                    this.saveBlocked = false;
                    this.blockedHash = null;
                    return true;
                }
                this.blockedMtime = current;
                this.blockedHash =
                    CorruptJsonGuard.FileHash(this.usagePath!);
                return false;
            }
        }

        // 日付と回数だけを原子的書き込みで保存する。失敗しても
        // 例外は投げず、メモリ上の値で判定を続ける (ログは連打しない)。
        private void SaveLocked() {
            if (this.usagePath == null) return;
            if (this.saveBlocked && !this.TryUnblockLocked()) return;
            try {
                Directory.CreateDirectory(
                    Path.GetDirectoryName(this.usagePath)!);
                string json = JsonSerializer.Serialize(
                    new ApiUsageFile {
                        DateJst = this.dailyDate.ToString("yyyy-MM-dd",
                            System.Globalization.CultureInfo
                                .InvariantCulture),
                        Count = this.dailyCount,
                    },
                    new JsonSerializerOptions { WriteIndented = true });
                string tmpPath = this.usagePath + ".tmp";
                File.WriteAllText(tmpPath, json);
                if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) {
                    File.SetUnixFileMode(tmpPath,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
                File.Move(tmpPath, this.usagePath, true);
                this.consecutiveSaveFailures = 0;
            } catch (Exception e) {
                this.consecutiveSaveFailures++;
                if (this.consecutiveSaveFailures == 1
                        || this.consecutiveSaveFailures % 100 == 0)
                    Console.WriteLine("rate limit: daily api usage"
                        + " save error: " + e.GetType().Name
                        + " (failures=" + this.consecutiveSaveFailures
                        + ", keeping count in memory)");
            }
        }

        // 現在の間隔 (秒)。往復が続くほど倍々、上限あり。
        internal static int IntervalSeconds(int baseSeconds, int streak) {
            if (baseSeconds <= 0) return 0;
            long interval = (long)baseSeconds << Math.Min(streak, 10);
            return (int)Math.Min(interval, MaxIntervalSeconds);
        }

        // 返信してよいか・どれだけ待つかを決める。記録は Commit で行う
        // (連投の最後の1件だけが実際に返信されるため)。
        private string PartnerKey(string key) =>
            this.runtimeState?.HashKey(key) ?? key;

        private void PersistStreaksLocked(DateTime nowUtc) {
            if (this.runtimeState == null) return;
            var entries = this.partners
                .Where(kv => (nowUtc - kv.Value.LastReplyAt).TotalSeconds
                    < ResetAfterSeconds)
                .Select(kv => new ReplyStreakEntry {
                    KeyHash = kv.Key,
                    LastReplyAtUtc =
                        RuntimeStateStore.FormatUtc(kv.Value.LastReplyAt),
                    Streak = kv.Value.Streak,
                }).ToList();
            this.runtimeState.Update(d => d.ReplyStreaks = entries);
        }

        public Plan MakePlan(string key, DateTime nowUtc,
                int baseIntervalSeconds, int dailyApiLimit) {
            key = this.PartnerKey(key);
            lock (this.gate) {
                this.RollDaily(nowUtc);
                if (dailyApiLimit > 0 && this.dailyCount >= dailyApiLimit) {
                    return new Plan(true, TimeSpan.Zero, 0, TimeSpan.Zero);
                }
                if (baseIntervalSeconds <= 0
                        || !this.partners.TryGetValue(key, out var state)) {
                    return new Plan(false, TimeSpan.Zero, 0,
                        TimeSpan.FromSeconds(Math.Max(0, baseIntervalSeconds)));
                }
                double gap = (nowUtc - state.LastReplyAt).TotalSeconds;
                int streak = gap >= ResetAfterSeconds ? 0 : state.Streak;
                int interval = IntervalSeconds(baseIntervalSeconds, streak);
                double delay = Math.Max(0, interval - gap);
                return new Plan(false, TimeSpan.FromSeconds(delay), streak,
                    TimeSpan.FromSeconds(interval));
            }
        }

        // 実際に返信する (APIを呼ぶ) 時点で記録する。
        // incomingAt は相手の発言時刻。こちらの前回返信直後の即レスなら
        // 往復ストリークを伸ばし、間が空いていれば1段戻す。
        // 日次上限に達していたら false (返信しない)。
        public bool Commit(string key, DateTime nowUtc, DateTime incomingAt,
                int baseIntervalSeconds, int dailyApiLimit) {
            key = this.PartnerKey(key);
            lock (this.gate) {
                this.RollDaily(nowUtc);
                if (dailyApiLimit > 0 && this.dailyCount >= dailyApiLimit) {
                    return false;
                }
                this.CountDailyLocked();
                if (!this.partners.TryGetValue(key, out var state)) {
                    state = new PartnerState { LastReplyAt = nowUtc, Streak = 0 };
                    this.partners[key] = state;
                    this.PersistStreaksLocked(nowUtc);
                    return true;
                }
                double gap = (nowUtc - state.LastReplyAt).TotalSeconds;
                double incomingGap = (incomingAt - state.LastReplyAt).TotalSeconds;
                int rapidWindow = Math.Max(30, baseIntervalSeconds * 3);
                if (gap >= ResetAfterSeconds) state.Streak = 0;
                else if (incomingGap <= rapidWindow) state.Streak++;
                else state.Streak = Math.Max(0, state.Streak - 1);
                state.LastReplyAt = nowUtc;
                if (this.partners.Count > 256) {
                    var stale = this.partners
                        .Where(kv => (nowUtc - kv.Value.LastReplyAt).TotalSeconds
                            >= ResetAfterSeconds)
                        .Select(kv => kv.Key).ToList();
                    foreach (string k in stale) this.partners.Remove(k);
                }
                this.PersistStreaksLocked(nowUtc);
                return true;
            }
        }

        // 日次上限の確認と加算だけ (ボイス返答など間隔制限の対象外用)。
        public bool TryCountDaily(DateTime nowUtc, int dailyApiLimit) {
            lock (this.gate) {
                this.RollDaily(nowUtc);
                if (dailyApiLimit > 0 && this.dailyCount >= dailyApiLimit) {
                    return false;
                }
                this.CountDailyLocked();
                return true;
            }
        }

        internal int DailyCount(DateTime nowUtc) {
            lock (this.gate) {
                this.RollDaily(nowUtc);
                return this.dailyCount;
            }
        }
    }
}
