using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LibreMetaverse;

namespace SecondBot.Client {

    // お気に入りの場所への定期巡回。
    //
    // セキュリティの前提 (設計時にGeminiのレビューを受けた):
    // - 巡回先と時間帯は patrol.json (実行ファイルと同じ場所、Git管理外、権限600)。
    //   チャットからは追加・変更できない。運用者がファイルを編集する形のみ。
    // - 移動時に場所名を周囲へ言わない。開始時刻にゆらぎを持たせ、行動を予測されにくくする。
    // - 手動テレポの後は30分間巡回を止め、手動移動と巡回の引き戻し合い (往復ループ) を防ぐ。
    // - テレポート失敗が続く場所は、その時間帯の間あきらめる (サーキットブレーカー)。
    //
    // patrol.json の例は samples/patrol_sample.json を参照。変更は再起動なしで読み直し、
    // 壊れたJSONでは前の設定を保持する。時刻は日本時間 (JST, UTC+9) で判定する。

    public class PatrolPlace {
        public string Name { get; set; } = "";
        public string Sim { get; set; } = "";
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }
        // "HH:mm"。空なら時間帯なし (既定の場所として使う)
        public string From { get; set; } = "";
        public string To { get; set; } = "";
        // 曜日指定 (Mon/Tue/Wed/Thu/Fri/Sat/Sun)。空なら毎日。
        public List<string> Days { get; set; } = new List<string>();
        // ランダム発言を許可するか。サンドボックスでは既定でオフ
        // (Kind が sandbox のときはこの値によらずオフ。作業の邪魔になるため)。
        public bool AllowRandomChat { get; set; } = true;
        // どのような場所かの説明 (例: いつもの休憩場所、ダンスフロア、サンドボックス)。
        public string Description { get; set; } = "";
        // 場所の種別。sandbox のときだけオブジェクト作成 (build) ができる。
        public string Kind { get; set; } = "";
        // この場所でできることの候補。自律行動が気分で選ぶ。
        // loiter (うろうろ) / sit_pad (ダンスパッドに座る) / sit_chair (椅子に座る) /
        // stand (立つ) / idle (ぼーっとする) / build (サンドボックスで物を作る)
        public List<string> Actions { get; set; } = new List<string>();
        // 会話で「○○へ行って」と頼める場所かどうか (issue #163 第3段階)。
        // 既定 false: 巡回先が全部知られてしまうのを避け、運用者が
        // 頼まれてよい場所だけ true にする。仲いい人以上・確認必須は
        // 意図側 (teleportCommand L2) で守る。
        public bool Askable { get; set; } = false;
        // 会話で使う別名 (任意)。確認要約・候補一覧には最初の別名を
        // 優先して出し、正式名を出したくない場所に使える。
        public List<string> Aliases { get; set; } = new List<string>();
        // イベントエリア向け: 人が増えてきたらイベント開始と判断し、
        // うろうろを止めて端っこで座り、ランダム発言も止める
        // (EventCrowdWatch)。既定 false で、運用者がイベント開催地
        // と分かっている場所だけ true にする。公開版既定は安全側
        // (全場所 false のサンプル) のまま。
        // 全体設定 event-crowd.json の mode (既定 off) も有効な
        // ときだけ働く (場所フラグと全体設定の両方が必要)。
        public bool EventSitOnCrowd { get; set; } = false;
        // イベントエリア向け (はっちゃけモード、EventSitOnCrowd の
        // 対): 人が増えてきたらイベント開始と判断し、集まりの
        // 重心近くへ寄って、既存のダンス・ジェスチャーで一緒に
        // 盛り上がる。ランダム発言は止めない。既定 false で、
        // 運用者が盛り上がってよい場所だけ true にする。
        // EventSitOnCrowd とは排他で、両方 true のときは安全側の
        // EventSitOnCrowd を優先し警告ログを出す
        // (EventCrowdWatch.ResolvePlaceMode)。
        // 全体設定 event-crowd.json の mode も有効なときだけ働く。
        public bool EventJoinOnCrowd { get; set; } = false;
    }

    // 会話で頼める既知場所。Destination は Sim/X/Y/Z 形式で、
    // 相手・LLM・診断ログには出さない。Id は場所の内容ハッシュで、
    // 設定が変われば一致しなくなり実行時に弾かれる (すり替え防止)。
    public sealed record KnownPlace(UUID Id, string DisplayName,
        IReadOnlyList<string> Names, string Destination);

    public class PatrolConfig {
        public bool Enabled { get; set; } = false;
        // 開始時刻のゆらぎ (分)。0で無効
        public int JitterMinutes { get; set; } = 5;
        public List<PatrolPlace> Places { get; set; } = new List<PatrolPlace>();
        // 時間帯に当てはまらないときにいる場所の Name。空なら巡回しない
        public string DefaultPlace { get; set; } = "";
    }

    public class Patrol {
        // 目的地と同じシムでこの距離以内にいたら、テレポートせず到着扱いにする。
        // 再起動直後は currentPlaceName が空で、すでに目的地にいても同じ場所への
        // テレポートを試して "Could not teleport closer to destination" で
        // 失敗回数を積み上げてしまうため (2026-12-18 実ログで確認)。
        public const double ArrivalDistanceMeters = 20.0;

        private readonly string configPath;
        private PatrolConfig config = new PatrolConfig();
        private readonly ConfigReloadGate reloadGate = new ConfigReloadGate();
        private bool warnedMissingConfig = false;
        private bool paused = false;
        private DateTime suspendUntil = DateTime.MinValue; // 手動テレポ後の抑制
        private string currentPlaceName = "";              // 最後に巡回で移動した (or いるはずの) 場所
        private string failedPlaceName = "";
        private int failCount = 0;
        private DateTime nextRetry = DateTime.MinValue;
        private DateTime lastCheck = DateTime.MinValue;
        private DateTime lastWatchdogReturn = DateTime.MinValue; // 見守り帰還のクールダウン
        private readonly RuntimeStateStore? runtimeState;

        public Patrol(string? configPath = null,
                RuntimeStateStore? runtimeState = null) {
            this.configPath = configPath ?? Path.Combine(AppContext.BaseDirectory, "patrol.json");
            this.runtimeState = runtimeState;
            // 巡回停止・手動移動後の抑制・テレポ失敗の抑制は
            // 再起動で忘れない (issue #213 棚卸し)。
            if (runtimeState != null) {
                var saved = runtimeState.Snapshot();
                this.paused = saved.PatrolPaused;
                var now = DateTime.UtcNow;
                if (RuntimeStateStore.ParseUtc(
                        saved.PatrolSuspendUntilUtc, now, true) is DateTime su
                        && su > now) this.suspendUntil = su;
                this.failedPlaceName = saved.PatrolFailedPlace;
                this.failCount = saved.PatrolFailCount;
                if (RuntimeStateStore.ParseUtc(
                        saved.PatrolNextRetryUtc, now, true) is DateTime nr)
                    this.nextRetry = nr;
            }
        }

        private void PersistRuntimeState() {
            this.runtimeState?.Update(d => {
                d.PatrolPaused = this.paused;
                d.PatrolSuspendUntilUtc = this.suspendUntil > DateTime.UtcNow
                    ? RuntimeStateStore.FormatUtc(this.suspendUntil) : "";
                d.PatrolFailedPlace = this.failedPlaceName;
                d.PatrolFailCount = this.failCount;
                d.PatrolNextRetryUtc = this.nextRetry > DateTime.MinValue
                    ? RuntimeStateStore.FormatUtc(this.nextRetry) : "";
            });
        }

        public bool Paused => this.paused;

        // 会話で頼める場所 (Askable な巡回先)。巡回自体が無効でも
        // 場所リストとしては使う。座標が不正な場所は除く。
        public IReadOnlyList<KnownPlace> KnownPlaces() {
            this.ReloadConfig();
            var config = this.config;
            var places = new List<KnownPlace>();
            foreach (var place in config.Places) {
                if (!place.Askable) continue;
                string destination = place.Sim.Trim() + "/"
                    + place.X.ToString(CultureInfo.InvariantCulture) + "/"
                    + place.Y.ToString(CultureInfo.InvariantCulture) + "/"
                    + place.Z.ToString(CultureInfo.InvariantCulture);
                if (!IntentL2Arguments.ValidLocation(destination)) continue;
                var aliases = (place.Aliases ?? new List<string>())
                    .Select(a => (a ?? "").Trim())
                    .Where(a => a.Length > 0).Take(8).ToList();
                string display = aliases.Count > 0 ? aliases[0] : place.Name.Trim();
                var names = new List<string> { place.Name.Trim(), place.Sim.Trim() };
                names.AddRange(aliases);
                places.Add(new KnownPlace(PlaceId(place, aliases), display,
                    names, destination));
            }
            return places;
        }

        // 実行時再検証用: Id が現在の設定の場所と一致するか。
        public KnownPlace? KnownPlaceById(UUID id) =>
            this.KnownPlaces().FirstOrDefault(p => p.Id == id);

        private static UUID PlaceId(PatrolPlace place, List<string> aliases) {
            string material = string.Join("\n",
                place.Name.Trim(), place.Sim.Trim(),
                place.X.ToString(CultureInfo.InvariantCulture),
                place.Y.ToString(CultureInfo.InvariantCulture),
                place.Z.ToString(CultureInfo.InvariantCulture),
                string.Join(",", aliases));
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(material));
            var id = new UUID(hash.Take(16).ToArray(), 0);
            return id == UUID.Zero ? new UUID(1) : id;
        }

        // 今いるはずの巡回場所 (自律行動の候補取得用)。いなければ null。
        public PatrolPlace CurrentPlace() {
            var config = this.config;
            if (!config.Enabled || this.paused) return null;
            if (DateTime.UtcNow < this.suspendUntil) return null;
            return config.Places.Find(p => p.Name == this.currentPlaceName);
        }
        // 歩ける場所の地図の集計で役割名を付けるための巡回地点一覧
        // (issue #208)。Sim名はハッシュ照合にだけ使い、出力しない。
        internal List<PatrolPlace> PlacesForWalkMap() {
            this.ReloadConfig();
            return this.config.Places?.ToList() ?? new List<PatrolPlace>();
        }
        public void Pause() { this.paused = true; this.PersistRuntimeState(); }
        public void Resume() {
            this.paused = false;
            this.currentPlaceName = "";
            this.PersistRuntimeState();
        }

        // 手動テレポ (既存コマンド・招待・帰宅) の後に呼ぶ。30分間は巡回で引き戻さない。
        public void SuspendForManualMove() {
            this.suspendUntil = DateTime.UtcNow.AddMinutes(30);
            this.currentPlaceName = "";
            this.PersistRuntimeState();
        }

        private void ReloadConfig() {
            DateTime mtime = DateTime.MinValue;
            long size = -1;
            try {
                var stat = ConfigReloadGate.Stat(this.configPath);
                if (stat == null) {
                    // 消されたら巡回無効へ戻す (issue #195)
                    this.config = new PatrolConfig();
                    this.currentPlaceName = "";
                    this.reloadGate.Reset();
                    // patrol.json が無いと巡回は無効になる。無言で止まると
                    // デプロイで引き継ぎ忘れても気づけない (2026-12-23の事故) ため、
                    // 無い状態に入ったときに1回だけ警告する。
                    if (!this.warnedMissingConfig) {
                        this.warnedMissingConfig = true;
                        Console.WriteLine("patrol: WARNING patrol.json not found, patrol disabled");
                    }
                    return;
                }
                this.warnedMissingConfig = false;
                (mtime, size) = stat.Value;
                if (!this.reloadGate.ShouldAttempt(mtime, size, DateTime.UtcNow)) return;
                string json = File.ReadAllText(this.configPath);
                var loaded = JsonSerializer.Deserialize<PatrolConfig>(json,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (loaded == null)
                    throw new InvalidDataException("patrol.json is null");
                loaded.Places = (loaded.Places ?? new List<PatrolPlace>()).FindAll(IsValidPlace);
                loaded.DefaultPlace ??= "";
                loaded.JitterMinutes = Math.Clamp(loaded.JitterMinutes, 0, 60);
                foreach (var place in loaded.Places) {
                    place.From ??= ""; place.To ??= "";
                    place.Days = (place.Days ?? new List<string>())
                        .Where(d => d != null).ToList();
                    place.Description ??= ""; place.Kind ??= "";
                    place.Actions = (place.Actions ?? new List<string>())
                        .Where(a => a != null).ToList();
                    place.Aliases = (place.Aliases ?? new List<string>())
                        .Where(a => a != null).ToList();
                }
                this.config = loaded;
                this.reloadGate.Succeeded(mtime, size);
                this.currentPlaceName = "";
                this.failCount = 0;
                Console.WriteLine("patrol: config loaded, enabled=" + loaded.Enabled
                    + ", places=" + loaded.Places.Count);
            } catch (Exception ex) {
                // 壊れたJSONや書き込み途中の読み込みでは前の設定を保持する。
                // 同じ壊れ方では例外ログを連打しない (issue #195)。
                if (this.reloadGate.Failed(mtime, size, DateTime.UtcNow))
                    Console.WriteLine("patrol: failed to load patrol.json, keeping previous config: " + ex.GetType().Name);
            }
        }

        private static bool IsValidPlace(PatrolPlace p) {
            if (p == null || string.IsNullOrWhiteSpace(p.Name) || string.IsNullOrWhiteSpace(p.Sim)) return false;
            if (p.X < 0 || p.X > 256 || p.Y < 0 || p.Y > 256 || p.Z < 0 || p.Z > 4096) return false;
            bool hasFrom = !string.IsNullOrWhiteSpace(p.From);
            bool hasTo = !string.IsNullOrWhiteSpace(p.To);
            if (hasFrom != hasTo) return false;
            if (hasFrom && (!TryParseTime(p.From, out _) || !TryParseTime(p.To, out _))) return false;
            return true;
        }

        private static bool TryParseTime(string s, out int minutes) {
            minutes = 0;
            var parts = (s ?? "").Trim().Split(':');
            if (parts.Length != 2) return false;
            if (!int.TryParse(parts[0], out int h) || !int.TryParse(parts[1], out int m)) return false;
            if (h < 0 || h > 23 || m < 0 || m > 59) return false;
            minutes = h * 60 + m;
            return true;
        }

        // その日のその場所の開始ゆらぎ (分)。日付と場所名から決まるので、同じ日は安定する。
        private int JitterFor(PatrolPlace place, DateTime jstNow) {
            int max = this.config.JitterMinutes;
            if (max <= 0) return 0;
            int hash = (jstNow.ToString("yyyyMMdd") + place.Name).GetHashCode();
            return Math.Abs(hash) % (max + 1);
        }

        // 現在いるべき場所。なければ null。
        public PatrolPlace TargetPlace(DateTime utcNow) {
            this.ReloadConfig();
            DateTime jst = utcNow.AddHours(9);
            int nowMin = jst.Hour * 60 + jst.Minute;
            string today = jst.DayOfWeek.ToString().Substring(0, 3); // Mon..Sun
            foreach (var place in this.config.Places) {
                if (string.IsNullOrWhiteSpace(place.From)) continue;
                if (place.Days != null && place.Days.Count > 0
                        && !place.Days.Exists(d => string.Equals(d, today, StringComparison.OrdinalIgnoreCase))) {
                    continue;
                }
                TryParseTime(place.From, out int from);
                TryParseTime(place.To, out int to);
                from += this.JitterFor(place, jst);
                bool inRange = from < to
                    ? (nowMin >= from && nowMin < to)
                    : (nowMin >= from || nowMin < to); // 日付跨ぎ
                if (inRange) return place;
            }
            if (!string.IsNullOrWhiteSpace(this.config.DefaultPlace)) {
                return this.config.Places.Find(p => p.Name == this.config.DefaultPlace);
            }
            return null;
        }

        // 現在位置が目的地の到着圏内かどうか (同じシムであることは呼び出し側で確認する)。
        public static double DistanceTo(PatrolPlace place, float x, float y, float z) {
            double dx = place.X - x;
            double dy = place.Y - y;
            double dz = place.Z - z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        // 1分ごとに呼ばれる想定。移動が必要なら移動先を返し、呼び出し側がテレポートする。
        // 会話中かどうかと現在位置 (シム名・座標) は呼び出し側が渡す。
        public PatrolPlace Check(bool inConversation, string currentSim,
                float currentX, float currentY, float currentZ) {
            DateTime utcNow = DateTime.UtcNow;
            if ((utcNow - this.lastCheck).TotalSeconds < 50) return null;
            this.lastCheck = utcNow;
            this.ReloadConfig();
            if (!this.config.Enabled || this.paused) return null;
            if (utcNow < this.suspendUntil) return null;

            var target = this.TargetPlace(utcNow);
            if (target == null) return null;
            // 目的地のシムにすでにいるなら到着として記録する。
            // ランディングポイントに飛ばされて座標が離れていても同じシムなら到着扱い
            // (その後の移動は自律行動やbuild側が行う)。会話中でも記録はする。
            if (!string.IsNullOrWhiteSpace(currentSim)
                    && string.Equals(target.Sim, currentSim, StringComparison.OrdinalIgnoreCase)
                    && target.Name != this.currentPlaceName) {
                this.currentPlaceName = target.Name;
                this.failedPlaceName = "";
                this.failCount = 0;
                Console.WriteLine("patrol: already in " + target.Name
                    + " sim (" + currentSim + "), treating as arrived");
                return null;
            }
            if (inConversation) return null; // 会話が終わるまで延期
            if (target.Name == this.currentPlaceName) {
                // 見守り: 巡回地点にいるはずなのに離れすぎた・落ちた場合は戻る。
                // うろうろで海底に落ちてそのまま暮らすのを防ぐ。
                if (!string.IsNullOrWhiteSpace(currentSim)
                        && string.Equals(target.Sim, currentSim, StringComparison.OrdinalIgnoreCase)
                        && (utcNow - this.lastWatchdogReturn).TotalMinutes >= 10) {
                    double dx = target.X - currentX;
                    double dy = target.Y - currentY;
                    double horizontal = Math.Sqrt(dx * dx + dy * dy);
                    bool fallen = currentZ < target.Z - 10;
                    if (horizontal > 60 || fallen) {
                        Console.WriteLine("patrol watchdog: too far from " + target.Name
                            + " (horizontal=" + horizontal.ToString("F1") + "m"
                            + ", z=" + currentZ.ToString("F1") + " destZ=" + target.Z.ToString("F1")
                            + "), returning");
                        this.lastWatchdogReturn = utcNow;
                        this.currentPlaceName = "";
                        return target;
                    }
                }
                return null;
            }
            // ログイン直後などで今いるシムがまだ分からない間は試さない。
            // ここで失敗すると failCount が増え、到着判定まで巻き込んでしまう。
            if (string.IsNullOrWhiteSpace(currentSim)) {
                Console.WriteLine("patrol: current sim unknown, deferring check for " + target.Name);
                return null;
            }
            // すでに目的地の近くにいるなら、テレポートせず到着として記録する。
            // 過去の失敗回数が残っていても到着でリセットする。
            if (string.Equals(target.Sim, currentSim, StringComparison.OrdinalIgnoreCase)) {
                double distance = DistanceTo(target, currentX, currentY, currentZ);
                if (distance <= ArrivalDistanceMeters) {
                    this.currentPlaceName = target.Name;
                    this.failedPlaceName = "";
                    this.failCount = 0;
                    Console.WriteLine("patrol: already near " + target.Name
                        + " (sim=" + currentSim
                        + ", pos=" + currentX.ToString("F1") + "," + currentY.ToString("F1")
                        + "," + currentZ.ToString("F1")
                        + ", dest=" + target.X.ToString("F1") + "," + target.Y.ToString("F1")
                        + "," + target.Z.ToString("F1")
                        + ", distance=" + distance.ToString("F1") + "m), treating as arrived");
                    return null;
                }
            }
            if (target.Name == this.failedPlaceName) {
                if (this.failCount >= 3) return null; // その時間帯はあきらめる
                if (utcNow < this.nextRetry) return null;
            }
            return target;
        }

        public void ReportResult(PatrolPlace place, bool success) {
            if (success) {
                this.currentPlaceName = place.Name;
                this.failedPlaceName = "";
                this.failCount = 0;
                this.PersistRuntimeState();
                Console.WriteLine("patrol: moved to " + place.Name);
            } else {
                if (this.failedPlaceName != place.Name) {
                    this.failedPlaceName = place.Name;
                    this.failCount = 0;
                }
                this.failCount++;
                this.nextRetry = DateTime.UtcNow.AddMinutes(10);
                this.PersistRuntimeState();
                Console.WriteLine("patrol: teleport to " + place.Name + " failed ("
                    + this.failCount + " times)");
            }
        }
    }
}
