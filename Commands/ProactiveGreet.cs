using System.Text.Json;
using LibreMetaverse;

namespace SecondBot.Client {
    // 自分から話しかける (改善案7番)。
    //
    // 公開版デフォルトは完全オフ。BOTフォルダの greet.json で
    // mode=shadow にすると、実際に喋らず greet: ログに
    // 「挨拶したはず」と理由だけ出す影モードになる。実環境で
    // 接近検知の精度とうざがられない距離感を確認してから
    // mode=on にする前提。設定値にはコード側の硬い上限があり、
    // 壊れたJSONでは即オフに倒す (中途半端な設定で動かさない)。
    // ログに名前・UUIDは出さず、区分と距離帯だけ残す。
    enum GreetMode { Off, Shadow, On }

    class GreetConfig {
        public GreetMode Mode = GreetMode.Off;
        // known = 仲いい人/SLフレンド/会話記憶のある人だけ、anyone = 初めての人も
        public bool Anyone;
        public double DistanceMeters = 10;
        public double MaxHeightDiff = 3;
        public int StaySeconds = 25;
        public int GlobalIntervalMinutes = 30;
        public int SamePersonDays = 7;

        internal static GreetConfig FromJson(string json) {
            var config = new GreetConfig();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("greet.json root is not an object");
            foreach (var prop in doc.RootElement.EnumerateObject()) {
                if (prop.Name.StartsWith("_")) continue;
                switch (prop.Name) {
                    case "mode" when prop.Value.ValueKind == JsonValueKind.String:
                        config.Mode = prop.Value.GetString()?.Trim().ToLowerInvariant() switch {
                            "shadow" => GreetMode.Shadow,
                            "on" => GreetMode.On,
                            _ => GreetMode.Off,
                        };
                        break;
                    case "target" when prop.Value.ValueKind == JsonValueKind.String:
                        config.Anyone = string.Equals(prop.Value.GetString()?.Trim(),
                            "anyone", StringComparison.OrdinalIgnoreCase);
                        break;
                    case "distanceMeters" when prop.Value.TryGetDouble(out double d):
                        config.DistanceMeters = Math.Clamp(d, 3, 12);
                        break;
                    case "maxHeightDiff" when prop.Value.TryGetDouble(out double h):
                        config.MaxHeightDiff = Math.Clamp(h, 1, 5);
                        break;
                    case "staySeconds" when prop.Value.TryGetInt32(out int s):
                        config.StaySeconds = Math.Clamp(s, 10, 300);
                        break;
                    case "globalIntervalMinutes" when prop.Value.TryGetInt32(out int g):
                        config.GlobalIntervalMinutes = Math.Clamp(g, 10, 1440);
                        break;
                    case "samePersonDays" when prop.Value.TryGetInt32(out int p):
                        config.SamePersonDays = Math.Clamp(p, 1, 365);
                        break;
                }
            }
            return config;
        }
    }

    class GreetConfigStore {
        readonly string path;
        GreetConfig current = new GreetConfig();
        readonly ConfigReloadGate reloadGate = new ConfigReloadGate();

        public GreetConfigStore(string path) { this.path = path; }

        public GreetConfig Current {
            get {
                DateTime currentMtime = DateTime.MinValue;
                long size = -1;
                try {
                    var stat = ConfigReloadGate.Stat(this.path);
                    if (stat == null) {
                        this.current = new GreetConfig();
                        this.reloadGate.Reset();
                        return this.current;
                    }
                    (currentMtime, size) = stat.Value;
                    if (this.reloadGate.ShouldAttempt(currentMtime, size, DateTime.UtcNow)) {
                        this.current = GreetConfig.FromJson(File.ReadAllText(this.path));
                        this.reloadGate.Succeeded(currentMtime, size);
                        Console.WriteLine("greet: config loaded mode=" + this.current.Mode
                            + " target=" + (this.current.Anyone ? "anyone" : "known")
                            + " distance=" + this.current.DistanceMeters + "m"
                            + " stay=" + this.current.StaySeconds + "s");
                    }
                } catch (Exception ex) {
                    // 壊れた設定では即オフ (前の設定で動き続けない)。
                    // 再試行はゲートの間隔で、書き込み途中の一時失敗でも
                    // ファイルが変わらなくても復旧できる (issue #195)。
                    this.current = new GreetConfig();
                    if (this.reloadGate.Failed(currentMtime, size, DateTime.UtcNow))
                        Console.WriteLine("greet: config load failed, disabled: " + ex.GetType().Name);
                }
                return this.current;
            }
        }
    }

    // 挨拶した相手の記録。再起動後も同じ人に繰り返さない。
    // memory/greet-history.json に UUID -> 最終挨拶時刻(UTC ISO)。
    // 壊れたJSONは CorruptJsonGuard で退避してから保存し、履歴を
    // 黙って消さない。退避できない間は保存を止める (issue #193 の続き)。
    class GreetHistory {
        readonly string path;
        Dictionary<string, DateTime> entries = new();
        public DateTime LastGreetAt = DateTime.MinValue;
        bool loaded;
        // 最後に正常に読んだ (または自分で保存した) ファイルのmtime。
        // 外部編集を検知して読み直すために持つ (issue #200)。
        DateTime loadedMtime = DateTime.MinValue;
        // 壊れたファイルの退避に失敗した間は保存を止める。
        // ファイルが直されるか消えれば次の読み直しで解除する。
        bool saveBlocked;
        DateTime blockedMtime = DateTime.MinValue;
        string? blockedHash = null;
        string? pendingMergeSavedHash = null;
        // 保存停止に入った時点の履歴。停止中の記録を修復後の
        // 読み直しで消さないよう差分合流の基準にする (issue #200)。
        Dictionary<string, DateTime>? blockedSnapshot = null;
        // 退避でファイルが消えた状態。外部削除と区別し、メモリ上の
        // 履歴を消さないために持つ。
        bool expectMissing;

        public GreetHistory(string path) { this.path = path; }

        void Load() {
            if (!File.Exists(this.path)) {
                if (this.saveBlocked) {
                    // 壊れたファイルが消されたら保存停止を解除し、メモリ
                    // 内容を即保存する。snapshot は復元合流まで保持する。
                    this.saveBlocked = false;
                    this.blockedHash = null;
                    this.loaded = true;
                    this.expectMissing = true;
                    this.SaveEntries();
                } else if (this.loaded && !this.expectMissing) {
                    // 外部で削除されたら履歴も空へ戻す (issue #200)
                    this.entries.Clear();
                    this.LastGreetAt = DateTime.MinValue;
                    this.loadedMtime = DateTime.MinValue;
                    this.expectMissing = true;
                    this.blockedSnapshot = null;
                    this.pendingMergeSavedHash = null;
                } else {
                    this.loaded = true;
                }
                return;
            }
            DateTime current = File.GetLastWriteTimeUtc(this.path);
            if (this.loaded && !this.saveBlocked && current == this.loadedMtime) {
                if (this.blockedSnapshot == null) return;
                if (CorruptJsonGuard.FileHash(this.path)
                        == this.pendingMergeSavedHash) return;
            }
            // 保存停止中はmtime一致でも中身が変わっていれば読み直す。
            if (this.saveBlocked && current == this.blockedMtime
                    && CorruptJsonGuard.FileHash(this.path) == this.blockedHash)
                return;
            this.loaded = true;
            try {
                var raw = CorruptJsonGuard.LoadWithRetry<Dictionary<string, string>>(
                    this.path, file => file.Values.All(v => v != null));
                var parsed = new Dictionary<string, DateTime>();
                foreach (var kv in raw) {
                    if (DateTime.TryParse(kv.Value, null,
                            System.Globalization.DateTimeStyles.RoundtripKind, out var at)) {
                        // キーUUIDは小文字へ正規化し、重複は新しい方を残す
                        string key = kv.Key.ToLowerInvariant();
                        if (!parsed.TryGetValue(key, out var existing) || at > existing)
                            parsed[key] = at;
                    }
                }
                int merged = 0;
                if (this.blockedSnapshot != null) {
                    merged = CorruptJsonGuard.MergePendingChanges(
                        this.blockedSnapshot, this.entries, parsed);
                    this.blockedSnapshot = null;
                    this.pendingMergeSavedHash = null;
                }
                this.entries = parsed;
                this.LastGreetAt = parsed.Count > 0
                    ? parsed.Values.Max() : DateTime.MinValue;
                this.saveBlocked = false;
                this.blockedHash = null;
                this.loadedMtime = current;
                this.expectMissing = false;
                if (merged > 0) {
                    Console.WriteLine("greet: merged " + merged
                        + " history change(s) made while saving was blocked");
                    this.SaveEntries();
                }
            } catch (Exception e) {
                if (CorruptJsonGuard.TryQuarantine(
                        this.path, "GreetHistory", e.GetType().Name)) {
                    this.saveBlocked = false;
                    this.blockedHash = null;
                    this.loadedMtime = DateTime.MinValue;
                    this.expectMissing = true;
                    // メモリ内容を即保存し、snapshot は復元合流まで保持する。
                    this.SaveEntries();
                } else {
                    if (!this.saveBlocked)
                        this.blockedSnapshot =
                            new Dictionary<string, DateTime>(this.entries);
                    this.saveBlocked = true;
                    this.blockedMtime = current;
                    this.blockedHash = CorruptJsonGuard.FileHash(this.path);
                }
            }
        }

        public bool RecentlyGreeted(UUID uuid, DateTime now, int days) {
            this.Load();
            return this.entries.TryGetValue(uuid.ToString(), out var at)
                && now - at < TimeSpan.FromDays(days);
        }

        public void Record(UUID uuid, DateTime now) {
            this.Load();
            this.entries[uuid.ToString()] = now;
            this.LastGreetAt = now;
            // 古い記録と件数の上限でファイルが育ち続けないようにする。
            var cutoff = now.AddDays(-365);
            foreach (var key in this.entries.Where(kv => kv.Value < cutoff)
                    .Select(kv => kv.Key).ToList())
                this.entries.Remove(key);
            if (this.entries.Count > 1000) {
                foreach (var key in this.entries.OrderBy(kv => kv.Value)
                        .Take(this.entries.Count - 1000).Select(kv => kv.Key).ToList())
                    this.entries.Remove(key);
            }
            // 退避できていない壊れたファイルは上書きしない。
            // メモリ上の記録は残るので、稼働中の抑制は効き続ける。
            if (this.saveBlocked) {
                this.Load();
                if (this.saveBlocked) return;
            }
            this.SaveEntries();
        }

        void SaveEntries() {
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(this.path)!);
                string tmp = this.path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(
                    this.entries.ToDictionary(kv => kv.Key, kv => kv.Value.ToString("o")),
                    new JsonSerializerOptions { WriteIndented = true }));
                if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                    File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                File.Move(tmp, this.path, true);
                this.loadedMtime = File.GetLastWriteTimeUtc(this.path);
                this.expectMissing = false;
                if (this.blockedSnapshot != null)
                    this.pendingMergeSavedHash =
                        CorruptJsonGuard.FileHash(this.path);
            } catch (Exception ex) {
                Console.WriteLine("greet: history save failed: " + ex.GetType().Name);
            }
        }
    }

    record GreetCandidate(UUID Id, double Distance, double HeightDiff,
        bool Known, bool Sitting);

    // 通りすがり判定は固定時間だけに頼らず状態で見る:
    // 一定距離内に留まり続け、離れていっていない人だけが対象。
    class ProactiveGreetTracker {
        class Observation {
            public DateTime FirstSeen;
            public DateTime LastSeen;
            public double FirstDistance;
            public double LastDistance;
            public double MinDistance;
        }

        readonly Dictionary<UUID, Observation> observations = new();
        readonly Dictionary<string, int> suppressed = new();
        DateTime lastStatsAt = DateTime.MinValue;

        void Suppress(string reason) {
            this.suppressed[reason] = this.suppressed.GetValueOrDefault(reason) + 1;
        }

        // 抑制理由の統計を間引いて出す (影モードの判断材料)。
        public string? StatsDiagnostic(DateTime now) {
            if (this.suppressed.Count == 0) return null;
            if (now - this.lastStatsAt < TimeSpan.FromMinutes(30)) return null;
            this.lastStatsAt = now;
            string text = "greet: suppressed "
                + string.Join(" ", this.suppressed.OrderBy(kv => kv.Key)
                    .Select(kv => kv.Key + "=" + kv.Value));
            this.suppressed.Clear();
            return text;
        }

        // 挨拶すべき相手がいれば返す。blockedReason があれば全体抑制。
        public (GreetCandidate Candidate, double StaySeconds)? Update(
                DateTime now, IReadOnlyList<GreetCandidate> candidates,
                GreetConfig config, string? blockedReason, GreetHistory history) {
            var seen = new HashSet<UUID>();
            GreetCandidate? best = null;
            double bestStay = 0;
            foreach (var candidate in candidates) {
                seen.Add(candidate.Id);
                if (blockedReason != null) { this.Suppress(blockedReason); continue; }
                if (candidate.Distance > config.DistanceMeters) {
                    this.Suppress("far");
                    this.observations.Remove(candidate.Id);
                    continue;
                }
                if (candidate.HeightDiff > config.MaxHeightDiff) {
                    this.Suppress("height");
                    continue;
                }
                if (candidate.Sitting) { this.Suppress("sitting"); continue; }
                if (!config.Anyone && !candidate.Known) {
                    this.Suppress("unknown");
                    continue;
                }
                if (!this.observations.TryGetValue(candidate.Id, out var obs)
                        || now - obs.LastSeen > TimeSpan.FromSeconds(60)) {
                    obs = new Observation {
                        FirstSeen = now, FirstDistance = candidate.Distance,
                        MinDistance = candidate.Distance,
                    };
                    this.observations[candidate.Id] = obs;
                }
                obs.LastSeen = now;
                obs.LastDistance = candidate.Distance;
                obs.MinDistance = Math.Min(obs.MinDistance, candidate.Distance);
                double stay = (now - obs.FirstSeen).TotalSeconds;
                if (stay < config.StaySeconds) { this.Suppress("stay"); continue; }
                // 離れていっている人は通りすがりとして見送る。
                if (candidate.Distance > obs.FirstDistance + 2
                        && candidate.Distance > obs.MinDistance + 2) {
                    this.Suppress("leaving");
                    continue;
                }
                if (history.RecentlyGreeted(candidate.Id, now, config.SamePersonDays)) {
                    this.Suppress("recent-person");
                    continue;
                }
                if (now - history.LastGreetAt
                        < TimeSpan.FromMinutes(config.GlobalIntervalMinutes)) {
                    this.Suppress("global-interval");
                    continue;
                }
                if (best == null || candidate.Distance < best.Distance) {
                    best = candidate;
                    bestStay = stay;
                }
            }
            // 見えなくなった人の観測は捨てる (戻ってきたら最初から)。
            foreach (var id in this.observations.Keys.Where(id => !seen.Contains(id)).ToList())
                this.observations.Remove(id);
            return best == null ? null : (best, bestStay);
        }

        public void Forget(UUID id) => this.observations.Remove(id);
    }

    static class GreetPhrases {
        static readonly string[] Ja = {
            "こんにちは！いい天気だね。",
            "やっほー、元気？",
            "こんにちは、今日はどんな感じ？",
            "ねえねえ、最近どう？",
        };
        static readonly string[] En = {
            "Hi there! Nice day, isn't it?",
            "Hey, how's it going?",
            "Hello! How are you today?",
        };

        public static string Pick(Lang? lang, string language, Random random) {
            var pool = lang?.PatternsFor(language, "greet.phrases") ?? new List<string>();
            if (pool.Count == 0)
                pool = (language == "en" ? En : Ja).ToList();
            return pool[random.Next(pool.Count)];
        }
    }
}
