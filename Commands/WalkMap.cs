using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SecondBot.Client {
    // 歩ける場所の地図 (issue #208、段階1+2+3)。
    //
    // 段階1 (LoiterAvoidance): 地図なしの引っかかり回避。
    // 引っかかった方向をそのうろうろの間だけ覚えて避け、
    // 次の目標は近めに選び直し、逃げは逆向きだけでなく左右も試す。
    //
    // 段階2 (WalkMapRecorder): shadow記録と集計出力。
    // うろうろ歩行中に2m格子セルと向き付き辺の成功/失敗を覚える。
    // 段階3: mode=on で道選びに使う。目標は通行実績のあるセルと
    // その縁の未探索セルから選び、既知セル上のA*で中継点を出す。
    // 未知セルは高コストで通す (探索は許すが知っている道を優先)。
    // 引っかかった辺はしばらく一時的に避けて再計画する。
    // 範囲拡大 (段階4) は未実装で、現在半径は10mのまま。
    // 辺の予測一致率 (設計9.6) は日別集計で記録する。
    //
    // 日別指標 (前後比較用): JST日付ごとに直近31日分を
    // memory/walkmap/daily-metrics.json へ永続化し、集計
    // log/walkmap.json の daily 配列にも出す。含むのは件数と
    // 役割名ごとの被覆率だけで、個人名・UUID・リージョン名・
    // 座標は含めない。mode=off の日は記録しない (完全オフを
    // 守るため。daily にその日の行が無いこと自体が off の印)。
    // mode はその日に最後に記録が有効だったモード
    // (shadow/on)。指標の定義は README の walkmap 節が正。
    // 地図は位置履歴そのものなので扱いを厳しくする:
    // - リージョン名はファイル名にも中身にも残さない。BOTごとの
    //   ソルト付きハッシュにする (リージョン名は公開情報で総数も
    //   限られるため、素のハッシュは辞書照合で戻せてしまう。
    //   セキュリティレビュー指摘)
    // - ファイル権限600、フォルダ権限700、シンボリックリンク先は
    //   読み書きしない
    // - 会話・AI・ログへ出さない。ログは件数と理由だけ
    // - 集計スナップショット log/walkmap.json は役割名
    //   (現在地・巡回地点など) のみで、リージョン名も生の
    //   位置履歴 (時刻つき座標列) も含めない。セルの最終観測は
    //   日付までに粗くする
    // - 壊れたJSONは CorruptJsonGuard の作法で退避して保存停止、
    //   読み込み時に値の範囲と総数を検証する
    // 公開版デフォルトは mode=off (完全オフ)。

    enum WalkMapMode { Off, Shadow, On }

    class WalkMapConfig {
        public WalkMapMode Mode = WalkMapMode.Off;
        // 半径上限 (m)。既定30。30を超える値は上限引き上げの
        // 承認を経た設定変更でのみ入れる運用で、コード側の
        // 安全上限60でも止める。範囲拡大自体は未実装
        // (段階4) で、現在半径は10mのまま。
        public double RadiusLimitMeters = 30;
        // 範囲を自動で広げるか (段階4で使う。今回は記録のみ)。
        public bool Expand = true;
        // Second Life Maps連携 (段階5で使う。今回は未実装で、
        // true でも何も送らない)。
        public bool MapsLookup = false;
        // 古い記録を捨てる目安 (日)。
        public int RetentionDays = 90;

        internal const double RadiusLimitHardCap = 60;

        internal static WalkMapConfig FromJson(string json) {
            var config = new WalkMapConfig();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("walkmap.json root is not an object");
            foreach (var prop in doc.RootElement.EnumerateObject()) {
                if (prop.Name.StartsWith("_")) continue;
                switch (prop.Name) {
                    case "mode" when prop.Value.ValueKind == JsonValueKind.String:
                        config.Mode = prop.Value.GetString()?.Trim().ToLowerInvariant() switch {
                            "shadow" => WalkMapMode.Shadow,
                            "on" => WalkMapMode.On,
                            _ => WalkMapMode.Off,
                        };
                        break;
                    case "radiusLimitMeters" when prop.Value.TryGetDouble(out double r):
                        config.RadiusLimitMeters = Math.Clamp(r, 10, RadiusLimitHardCap);
                        break;
                    case "expand" when prop.Value.ValueKind is JsonValueKind.True
                            or JsonValueKind.False:
                        config.Expand = prop.Value.GetBoolean();
                        break;
                    case "mapsLookup" when prop.Value.ValueKind is JsonValueKind.True
                            or JsonValueKind.False:
                        config.MapsLookup = prop.Value.GetBoolean();
                        break;
                    case "retentionDays" when prop.Value.TryGetInt32(out int d):
                        config.RetentionDays = Math.Clamp(d, 7, 365);
                        break;
                }
            }
            return config;
        }
    }

    // greet.json と同じ作法: mtime再読み込み、壊れたら即オフ。
    class WalkMapConfigStore {
        readonly string path;
        WalkMapConfig current = new WalkMapConfig();
        readonly ConfigReloadGate reloadGate = new ConfigReloadGate();

        public WalkMapConfigStore(string path) { this.path = path; }

        public WalkMapConfig Current {
            get {
                DateTime currentMtime = DateTime.MinValue;
                long size = -1;
                try {
                    var stat = ConfigReloadGate.Stat(this.path);
                    if (stat == null) {
                        this.current = new WalkMapConfig();
                        this.reloadGate.Reset();
                        return this.current;
                    }
                    (currentMtime, size) = stat.Value;
                    if (this.reloadGate.ShouldAttempt(currentMtime, size, DateTime.UtcNow)) {
                        this.current = WalkMapConfig.FromJson(File.ReadAllText(this.path));
                        this.reloadGate.Succeeded(currentMtime, size);
                        Console.WriteLine("walkmap: config loaded mode=" + this.current.Mode
                            + " radiusLimit=" + this.current.RadiusLimitMeters + "m"
                            + " expand=" + this.current.Expand
                            + " mapsLookup=" + this.current.MapsLookup
                            + " retentionDays=" + this.current.RetentionDays
                            + (this.current.Mode == WalkMapMode.On
                                ? " note=routing" : ""));
                    }
                } catch (Exception ex) {
                    // 壊れた設定では即オフ (前の設定で動き続けない)。
                    this.current = new WalkMapConfig();
                    if (this.reloadGate.Failed(currentMtime, size, DateTime.UtcNow))
                        Console.WriteLine("walkmap: config load failed, disabled: "
                            + ex.GetType().Name);
                }
                return this.current;
            }
        }
    }

    // 段階1: そのうろうろの間だけの引っかかり方向の記憶。
    // 座標は持たず、方向 (角度) だけを短時間覚える。
    class LoiterAvoidance {
        // 避ける扇形の半角。狭すぎると少しずれた同じ壁へ再試行し、
        // 広すぎると行ける方向まで塞ぐ。
        internal const double AvoidHalfAngleDegrees = 35;
        static readonly TimeSpan MemorySpan = TimeSpan.FromMinutes(15);
        const int MaxSectors = 8;

        readonly List<(double Angle, DateTime ExpiresUtc)> sectors = new();

        public void Clear() => this.sectors.Clear();

        public void RecordStuck(double angleRadians, DateTime nowUtc) {
            this.Prune(nowUtc);
            for (int i = 0; i < this.sectors.Count; i++) {
                if (AngularDifferenceDegrees(this.sectors[i].Angle, angleRadians) <= 20) {
                    this.sectors[i] = (angleRadians, nowUtc + MemorySpan);
                    return;
                }
            }
            this.sectors.Add((angleRadians, nowUtc + MemorySpan));
            while (this.sectors.Count > MaxSectors) this.sectors.RemoveAt(0);
        }

        public bool IsAvoided(double angleRadians, DateTime nowUtc) {
            this.Prune(nowUtc);
            return this.sectors.Any(s =>
                AngularDifferenceDegrees(s.Angle, angleRadians)
                    <= AvoidHalfAngleDegrees);
        }

        void Prune(DateTime nowUtc) =>
            this.sectors.RemoveAll(s => s.ExpiresUtc <= nowUtc);

        internal static double AngularDifferenceDegrees(double a, double b) {
            double diff = Math.Abs((a - b) * 180.0 / Math.PI) % 360.0;
            return diff > 180.0 ? 360.0 - diff : diff;
        }

        // 方向の粗い区分 (8方位)。stuckログ用で、座標は出さない。
        internal static string SectorName(double angleRadians) {
            string[] names = { "E", "NE", "N", "NW", "W", "SW", "S", "SE" };
            double degrees = angleRadians * 180.0 / Math.PI;
            int index = (int)Math.Round(degrees / 45.0);
            index = ((index % 8) + 8) % 8;
            return names[index];
        }

        // 逃げ方向。逆向き固定にせず、引っかかりが続くほど
        // 左右へずらして試す (attempt は連続引っかかり回数)。
        internal static (double Angle, string Kind) EscapeDirection(
                double stuckAngleRadians, int attempt) {
            (double OffsetDegrees, string Kind)[] sequence = {
                (180, "reverse"), (250, "left"), (110, "right"),
                (290, "left"), (70, "right"),
            };
            var step = sequence[Math.Abs(attempt) % sequence.Length];
            return (stuckAngleRadians + step.OffsetDegrees * Math.PI / 180.0,
                step.Kind);
        }

        // 次のうろうろ目標を選ぶ。near=true なら現在地から3〜5m、
        // そうでなければ中心から半径内 (従来の四角い分布)。
        // 直近で引っかかった方向へは向けない。選べなければ null
        // (呼び出し側が従来のランダム選びへ倒す)。
        public (double X, double Y)? PickTarget(Random random,
                double centerX, double centerY,
                double currentX, double currentY,
                double radiusMeters, bool near, DateTime nowUtc) {
            for (int attempt = 0; attempt < 24; attempt++) {
                double targetX, targetY;
                if (near) {
                    double angle = random.NextDouble() * Math.PI * 2;
                    double distance = 3.0 + random.NextDouble() * 2.0;
                    targetX = currentX + Math.Cos(angle) * distance;
                    targetY = currentY + Math.Sin(angle) * distance;
                } else {
                    targetX = centerX + (random.NextDouble() * 2 - 1) * radiusMeters;
                    targetY = centerY + (random.NextDouble() * 2 - 1) * radiusMeters;
                }
                if (targetX < 1 || targetX > 255 || targetY < 1 || targetY > 255)
                    continue;
                double dx = targetX - currentX, dy = targetY - currentY;
                if (Math.Sqrt(dx * dx + dy * dy) < 2.0) continue;
                if (this.IsAvoided(Math.Atan2(dy, dx), nowUtc)) continue;
                return (targetX, targetY);
            }
            // 全部避ける方向だったら、最後の引っかかりの反対側へ
            // 近めに逃げる (その場で止まり続けない)。
            this.Prune(nowUtc);
            if (this.sectors.Count > 0) {
                double angle = this.sectors[^1].Angle + Math.PI
                    + (random.NextDouble() - 0.5) * Math.PI / 2;
                double distance = 3.0 + random.NextDouble() * 2.0;
                double targetX = Math.Clamp(
                    currentX + Math.Cos(angle) * distance, 1, 255);
                double targetY = Math.Clamp(
                    currentY + Math.Sin(angle) * distance, 1, 255);
                return (targetX, targetY);
            }
            return null;
        }
    }

    // 1回の観測。RegionName はハッシュ化のためだけに使い、
    // 保存もログ出力もしない。
    record WalkMapObservation(
        string RegionName, double X, double Y, double Z,
        bool Eligible, string? SkipReason,
        double? TargetX, double? TargetY,
        double CenterX, double CenterY, double CenterZ);

    // 集計スナップショットの役割名付け用。Sim はハッシュ照合
    // のためだけに使い、出力しない。Role は「巡回地点」
    // 「巡回地点（夜）」のような役割名 (場所の正式名は使わない)。
    record WalkMapRolePlace(string Role, string Sim, double X, double Y, double Z);

    // 段階3の経路。中継点はセル中心 (最後は目標そのもの)。
    // 件数は診断ログ用で、座標はログに出さない。
    record WalkMapRoute(
        List<(double X, double Y, double Z)> Waypoints,
        int KnownEdges, int UnknownEdges, int HardEdges);

    class WalkMapRecorder {
        internal const double CellSizeMeters = 2.0;
        internal const double LayerSizeMeters = 3.0;
        internal const int MaxRegions = 200;
        internal const int MaxCellsPerRegion = 20000;
        internal const int MaxEdgesPerRegion = 40000;
        // 現在のうろうろ半径。段階4の範囲拡大までは10m固定。
        internal const double CurrentRadiusMeters = 10.0;
        const long MaxMapFileBytes = 32L * 1024 * 1024;
        const int MaxCountValue = 1000000;
        // 日別指標の保持日数 (当日を含む直近31日、JST)。
        internal const int DailyRetentionDays = 31;
        const long MaxDailyFileBytes = 1024L * 1024;
        const int MaxCoverageRolesPerDay = 16;
        static readonly TimeSpan ObserveInterval = TimeSpan.FromSeconds(1.5);
        static readonly TimeSpan SaveInterval = TimeSpan.FromMinutes(3);
        static readonly TimeSpan SnapshotInterval = TimeSpan.FromMinutes(3);
        static readonly TimeSpan DiagnosticInterval = TimeSpan.FromMinutes(30);
        // 歩行としてあり得る速さの上限。これを超える跳び
        // (テレポート・落下・押し出し) は区切りとして捨てる。
        const double MaxWalkSpeed = 6.0;

        readonly string mapDirectory;
        readonly string snapshotPath;
        readonly string dailyMetricsPath;
        readonly object gate = new object();

        // 日別指標 (JST日付キー)。地図とは別ファイルに持ち、
        // リージョンが整理されても31日分の推移が残るようにする。
        readonly Dictionary<string, DailyMetrics> dailyMetrics = new();
        bool dailyLoaded;
        bool dailyDirty;
        bool dailySaveBlocked;
        // 直近の Tick/Flush で見たモード。辺・予測など内部
        // イベントの日別記録に使う (観測は off では来ない)。
        WalkMapMode lastMode = WalkMapMode.Off;

        class DailyMetrics {
            public string Mode = "shadow";
            public int Stuck, LoiterMoves, LoiterReached;
            public int RoutesPlanned, RouteFallbacks;
            public int RouteAbandoned, RouteCompleted;
            public int EdgeSuccess, EdgeFailure;
            public int PassableOk, PassableFail, HardOk, HardFail;
            // 役割名 -> その日最後の被覆率。
            public readonly Dictionary<string,
                (double CoverageRadius, double CoverageReliableRadius)>
                CoverageByRole = new();
        }

        byte[]? salt;
        bool saltBlocked;
        readonly Dictionary<string, string> hashCache = new();
        readonly Dictionary<string, RegionMap> regions = new();

        DateTime lastObserveAttemptUtc = DateTime.MinValue;
        DateTime nextSaveUtc = DateTime.MinValue;
        DateTime nextSnapshotUtc = DateTime.MinValue;
        DateTime nextDiagnosticUtc = DateTime.MinValue;
        string? lastRegionHash;
        WalkMapObservation? lastObservation;
        (int Gx, int Gy, int Layer)? lastCell;
        bool pendingEntry;
        // 引っかかり判定の窓: 目標までの距離が縮まない状態を見る。
        DateTime stuckWindowStartUtc = DateTime.MinValue;
        double stuckWindowStartDistance;
        double stuckWindowStartX, stuckWindowStartY;
        int stuckWindowObservations;
        double stuckEpisodeTargetX, stuckEpisodeTargetY;
        bool stuckEpisodeActive;
        readonly Dictionary<string, DateTime> lastEdgeFailureUtc = new();

        // 診断カウンタ (件数と理由だけ。座標・リージョン名なし)。
        int observedCount, cellCrossings, edgeSuccesses, edgeFailures;
        int selfRepairs, jumpsDiscarded;
        int routesPlanned, routeFallbacks, routeWaypoints;
        int targetsPickedFromMap;
        // 引っかかった辺の一時回避 (段階3)。キーは
        // ハッシュ:fromGx,fromGy->toGx,toGy、値は期限。
        // 座標そのものは保存もログ出力もしない。
        readonly Dictionary<string, DateTime> blockedEdges = new();
        // 直前に選んだ目標セル (同じ2点の往復を避ける。メモリのみ)。
        readonly Dictionary<string, (int, int)> lastPickedCell = new();
        readonly Dictionary<string, int> skippedReasons = new();

        class CellData {
            public int Pass, Stuck;
            public DateTime LastObservedUtc;
            public double RepZ;
        }

        class EdgeData {
            public int Success, Failure;
            public DateTime LastObservedUtc;
        }

        class RegionMap {
            public readonly Dictionary<(int, int, int), CellData> Cells = new();
            public readonly Dictionary<((int, int, int), (int, int, int)), EdgeData>
                Edges = new();
            public readonly Dictionary<((int, int, int), (int, int, int)), int>
                ConsecutiveFailures = new();
            public DateTime DecayedAtUtc = DateTime.MinValue;
            // 辺の予測一致率 (設計9.6) の日別集計。
            // キーはJST日付、値は [通れると予測して成功,
            // 通れると予測して失敗, 通りにくいと予測して成功,
            // 通りにくいと予測して失敗]。件数と日付だけを持つ。
            public readonly Dictionary<string, int[]> PredictionDaily = new();
            public bool Dirty;
            public bool SaveBlocked;
            public long FileBytes;
        }

        public WalkMapRecorder(string memoryDirectory, string logDirectory) {
            this.mapDirectory = Path.Combine(memoryDirectory, "walkmap");
            this.snapshotPath = Path.Combine(logDirectory, "walkmap.json");
            this.dailyMetricsPath = Path.Combine(
                this.mapDirectory, "daily-metrics.json");
        }

        internal string SnapshotPath => this.snapshotPath;
        internal string MapDirectory => this.mapDirectory;
        internal string DailyMetricsPath => this.dailyMetricsPath;

        // 日別指標と予測一致率の日付は日本時間で切る
        // (前後比較をジャーナルのJST日別集計と揃えるため)。
        // 日本に夏時間は無いので固定+9時間でよい。
        internal static string JstDate(DateTime nowUtc) =>
            nowUtc.AddHours(9).ToString("yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture);

        static string ModeName(WalkMapMode mode) =>
            mode.ToString().ToLowerInvariant();

        // その日の指標行を用意する。mode=off では記録しない
        // (行も作らない)。mode は最後に見た有効モードで上書き。
        DailyMetrics? EnsureDaily(DateTime nowUtc, WalkMapMode mode) {
            if (mode == WalkMapMode.Off) return null;
            this.LoadDailyMetrics(nowUtc);
            this.PruneDaily(nowUtc);
            string date = JstDate(nowUtc);
            if (!this.dailyMetrics.TryGetValue(date, out var daily)) {
                daily = new DailyMetrics { Mode = ModeName(mode) };
                this.dailyMetrics[date] = daily;
                this.dailyDirty = true;
            } else if (daily.Mode != ModeName(mode)) {
                daily.Mode = ModeName(mode);
                this.dailyDirty = true;
            }
            return daily;
        }

        void BumpDaily(DateTime nowUtc, WalkMapMode mode,
                Action<DailyMetrics> bump) {
            var daily = this.EnsureDaily(nowUtc, mode);
            if (daily == null) return;
            bump(daily);
            this.dailyDirty = true;
        }

        static int BumpCount(int value) =>
            Math.Min(value + 1, MaxCountValue);

        // うろうろ・経路の出来事は呼び出し側 (MyApplication) が
        // 数える。定義は README が正で、要約すると:
        // - LoiterMove: 新しい最終目標を選んで移動を発行した回数
        //   (中継点への移動と引っかかり後の逃げ移動は含めない)
        // - LoiterReached: その最終目標へ水平2m以内に近づけた
        //   回数 (1回のLoiterMoveにつき最大1回)
        // - LoiterStuck: 引っかかり判定 (目標が遠いのにほぼ
        //   動けていない) が発動した回数。ジャーナルの
        //   "loiter stuck" と同じ判定
        // - RouteCompleted: 経路の最終目標へ水平2m以内に
        //   近づけて経路を終えた回数
        // - RouteAbandoned: 経路が完了前に打ち切られた回数
        //   (中継点タイムアウト・引っかかり・座位/追従/ダンス/
        //   モード変更等の中断・うろうろ周期の終了)
        public void RecordLoiterMove(DateTime nowUtc, WalkMapMode mode) {
            lock (this.gate)
                this.BumpDaily(nowUtc, mode,
                    d => d.LoiterMoves = BumpCount(d.LoiterMoves));
        }

        public void RecordLoiterReached(DateTime nowUtc, WalkMapMode mode) {
            lock (this.gate)
                this.BumpDaily(nowUtc, mode,
                    d => d.LoiterReached = BumpCount(d.LoiterReached));
        }

        public void RecordLoiterStuck(DateTime nowUtc, WalkMapMode mode) {
            lock (this.gate)
                this.BumpDaily(nowUtc, mode,
                    d => d.Stuck = BumpCount(d.Stuck));
        }

        public void RecordRouteCompleted(DateTime nowUtc) {
            lock (this.gate)
                this.BumpDaily(nowUtc, WalkMapMode.On,
                    d => d.RouteCompleted = BumpCount(d.RouteCompleted));
        }

        public void RecordRouteAbandoned(DateTime nowUtc) {
            lock (this.gate)
                this.BumpDaily(nowUtc, WalkMapMode.On,
                    d => d.RouteAbandoned = BumpCount(d.RouteAbandoned));
        }

        // 1秒タイマーから呼ばれる。内部で間引く。
        // 失敗してもBOTは止めず、例外は種類だけログに出す。
        public void Tick(DateTime nowUtc, WalkMapConfig config,
                WalkMapObservation? observation,
                IReadOnlyList<WalkMapRolePlace> rolePlaces) {
            lock (this.gate) {
                this.lastMode = config.Mode;
                try {
                    // 記録が有効な日は、うろうろが無くても行を作る
                    // (分母0の日と off の日を区別できるように)。
                    if (config.Mode != WalkMapMode.Off)
                        this.EnsureDaily(nowUtc, config.Mode);
                    if (config.Mode != WalkMapMode.Off && observation != null)
                        this.Observe(nowUtc, observation);
                    else if (config.Mode == WalkMapMode.Off) {
                        this.lastObservation = null;
                        this.lastCell = null;
                        this.stuckEpisodeActive = false;
                    }
                } catch (Exception ex) {
                    Console.WriteLine("walkmap: observe failed: " + ex.GetType().Name);
                }
                try {
                    if (nowUtc >= this.nextSaveUtc) {
                        this.nextSaveUtc = nowUtc + SaveInterval;
                        this.SaveDirtyRegions(nowUtc, config);
                        this.SaveDailyMetrics(nowUtc);
                    }
                } catch (Exception ex) {
                    Console.WriteLine("walkmap: save failed: " + ex.GetType().Name);
                }
                try {
                    if (nowUtc >= this.nextSnapshotUtc) {
                        this.nextSnapshotUtc = nowUtc + SnapshotInterval;
                        this.WriteSnapshot(nowUtc, config, observation, rolePlaces);
                        // 被覆率の更新分も同じ周期で永続化する。
                        this.SaveDailyMetrics(nowUtc);
                    }
                } catch (Exception ex) {
                    Console.WriteLine("walkmap: snapshot failed: " + ex.GetType().Name);
                }
                try {
                    if (config.Mode != WalkMapMode.Off
                            && nowUtc >= this.nextDiagnosticUtc) {
                        this.nextDiagnosticUtc = nowUtc + DiagnosticInterval;
                        this.WriteDiagnostic(config);
                    }
                } catch (Exception ex) {
                    Console.WriteLine("walkmap: diagnostic failed: " + ex.GetType().Name);
                }
            }
        }

        // テストと終了時用に、保存とスナップショットを即行う。
        internal void Flush(DateTime nowUtc, WalkMapConfig config,
                WalkMapObservation? observation,
                IReadOnlyList<WalkMapRolePlace> rolePlaces) {
            lock (this.gate) {
                this.lastMode = config.Mode;
                if (config.Mode != WalkMapMode.Off)
                    this.EnsureDaily(nowUtc, config.Mode);
                this.SaveDirtyRegions(nowUtc, config);
                this.WriteSnapshot(nowUtc, config, observation, rolePlaces);
                this.SaveDailyMetrics(nowUtc);
                this.nextSaveUtc = nowUtc + SaveInterval;
                this.nextSnapshotUtc = nowUtc + SnapshotInterval;
            }
        }

        void Skip(string reason) =>
            this.skippedReasons[reason] =
                this.skippedReasons.GetValueOrDefault(reason) + 1;

        void Observe(DateTime nowUtc, WalkMapObservation observation) {
            if (nowUtc - this.lastObserveAttemptUtc < ObserveInterval) return;
            this.lastObserveAttemptUtc = nowUtc;
            if (!observation.Eligible) {
                this.Skip(observation.SkipReason ?? "ineligible");
                // 座位・飛行・追従・ダンス等を跨いで辺を記録しない。
                this.lastObservation = null;
                this.lastCell = null;
                this.pendingEntry = false;
                this.stuckEpisodeActive = false;
                return;
            }
            if (observation.X < 0 || observation.X >= 256
                    || observation.Y < 0 || observation.Y >= 256
                    || observation.Z < -50 || observation.Z > 1200) {
                this.Skip("position");
                this.lastObservation = null;
                this.lastCell = null;
                return;
            }
            string? hash = this.RegionHash(observation.RegionName);
            if (hash == null) {
                this.Skip("salt");
                return;
            }
            var region = this.GetOrLoadRegion(hash, nowUtc);
            var cell = CellOf(observation.X, observation.Y, observation.Z);
            this.observedCount++;

            bool baseline = this.lastObservation == null || this.lastCell == null
                || this.lastRegionHash != hash;
            if (!baseline) {
                double dt = (nowUtc - this.lastObserveTimeUtc).TotalSeconds;
                double dx = observation.X - this.lastObservation!.X;
                double dy = observation.Y - this.lastObservation.Y;
                double dz = observation.Z - this.lastObservation.Z;
                double horizontal = Math.Sqrt(dx * dx + dy * dy);
                if (dt <= 0 || dt > 10
                        || horizontal > MaxWalkSpeed * dt + 1.5
                        || Math.Abs(dz) > MaxWalkSpeed * dt + 1.5) {
                    // 跳びは区切りとして捨て、辺を記録しない。
                    this.jumpsDiscarded++;
                    this.Skip("jump");
                    baseline = true;
                    this.stuckEpisodeActive = false;
                }
            }
            if (baseline) {
                // 着地直後のセルは次回観測で歩行と確認できてから数える
                // (テレポート着地を「通れた」に混ぜない)。
                this.pendingEntry = true;
            } else {
                if (this.pendingEntry) {
                    this.CountCellPass(region, this.lastCell!.Value,
                        this.lastObservation!.Z, nowUtc);
                    this.pendingEntry = false;
                }
                if (cell != this.lastCell!.Value) {
                    this.RecordCrossing(region, this.lastCell.Value, cell,
                        observation.Z, nowUtc);
                } else {
                    // 同じセルに留まる間は積まない。最終観測だけ更新。
                    if (region.Cells.TryGetValue(cell, out var existing))
                        existing.LastObservedUtc = nowUtc;
                }
            }
            this.UpdateStuckDetection(nowUtc, region, observation, cell);
            this.lastObservation = observation;
            this.lastCell = cell;
            this.lastRegionHash = hash;
            this.lastObserveTimeUtc = nowUtc;
        }

        DateTime lastObserveTimeUtc = DateTime.MinValue;

        internal static (int Gx, int Gy, int Layer) CellOf(
                double x, double y, double z) {
            int gx = Math.Clamp((int)Math.Floor(x / CellSizeMeters), 0, 127);
            int gy = Math.Clamp((int)Math.Floor(y / CellSizeMeters), 0, 127);
            int layer = (int)Math.Floor(z / LayerSizeMeters);
            return (gx, gy, layer);
        }

        void CountCellPass(RegionMap region, (int, int, int) cell,
                double z, DateTime nowUtc) {
            if (!region.Cells.TryGetValue(cell, out var data)) {
                data = new CellData { RepZ = z };
                region.Cells[cell] = data;
            }
            data.Pass = Math.Min(data.Pass + 1, MaxCountValue);
            data.LastObservedUtc = nowUtc;
            double weight = Math.Min(data.Pass, 20);
            data.RepZ += (z - data.RepZ) / weight;
            region.Dirty = true;
        }

        void RecordCrossing(RegionMap region, (int, int, int) from,
                (int, int, int) to, double z, DateTime nowUtc) {
            // 1観測で複数セル跨いだら、途中のセルと辺も順に積む。
            var path = new List<(int, int, int)> { from };
            if (from.Item3 == to.Item3) {
                int x = from.Item1, y = from.Item2;
                int stepX = Math.Sign(to.Item1 - x), stepY = Math.Sign(to.Item2 - y);
                int dx = Math.Abs(to.Item1 - x), dy = Math.Abs(to.Item2 - y);
                int err = dx - dy;
                while (x != to.Item1 || y != to.Item2) {
                    int e2 = 2 * err;
                    if (e2 > -dy) { err -= dy; x += stepX; }
                    if (e2 < dx) { err += dx; y += stepY; }
                    path.Add((x, y, from.Item3));
                }
            } else {
                path.Add(to);
            }
            for (int i = 1; i < path.Count; i++) {
                this.CountCellPass(region, path[i], z, nowUtc);
                var key = (path[i - 1], path[i]);
                if (!region.Edges.TryGetValue(key, out var edge)) {
                    edge = new EdgeData();
                    region.Edges[key] = edge;
                }
                this.RecordPrediction(region, edge, succeeded: true, nowUtc);
                edge.Success = Math.Min(edge.Success + 1, MaxCountValue);
                edge.LastObservedUtc = nowUtc;
                region.ConsecutiveFailures.Remove(key);
                this.edgeSuccesses++;
                this.BumpDaily(nowUtc, this.lastMode,
                    d => d.EdgeSuccess = BumpCount(d.EdgeSuccess));
                region.Dirty = true;
            }
            this.cellCrossings++;
        }

        // 引っかかりは固定時間でなく状態で見る: 目標までの距離が
        // 観測を重ねても縮まず、位置もほぼ動いていないこと。
        void UpdateStuckDetection(DateTime nowUtc, RegionMap region,
                WalkMapObservation observation, (int, int, int) cell) {
            if (observation.TargetX == null || observation.TargetY == null) {
                this.stuckEpisodeActive = false;
                return;
            }
            double targetX = observation.TargetX.Value;
            double targetY = observation.TargetY.Value;
            double dx = targetX - observation.X, dy = targetY - observation.Y;
            double distance = Math.Sqrt(dx * dx + dy * dy);
            if (distance <= 2.0) {
                this.stuckEpisodeActive = false;
                return;
            }
            bool newEpisode = !this.stuckEpisodeActive
                || Math.Abs(targetX - this.stuckEpisodeTargetX) > 1.0
                || Math.Abs(targetY - this.stuckEpisodeTargetY) > 1.0;
            if (newEpisode) {
                this.stuckEpisodeActive = true;
                this.stuckEpisodeTargetX = targetX;
                this.stuckEpisodeTargetY = targetY;
                this.ResetStuckWindow(nowUtc, observation, distance);
                return;
            }
            this.stuckWindowObservations++;
            if (distance <= this.stuckWindowStartDistance - 0.5) {
                // 近づいている。窓を張り直す。
                this.ResetStuckWindow(nowUtc, observation, distance);
                return;
            }
            double movedX = observation.X - this.stuckWindowStartX;
            double movedY = observation.Y - this.stuckWindowStartY;
            double moved = Math.Sqrt(movedX * movedX + movedY * movedY);
            if (nowUtc - this.stuckWindowStartUtc >= TimeSpan.FromSeconds(6)
                    && this.stuckWindowObservations >= 4 && moved < 1.0) {
                this.RecordEdgeFailure(nowUtc, region, cell, dx, dy,
                    observation.Z);
                this.ResetStuckWindow(nowUtc, observation, distance);
            }
        }

        void ResetStuckWindow(DateTime nowUtc, WalkMapObservation observation,
                double distance) {
            this.stuckWindowStartUtc = nowUtc;
            this.stuckWindowStartDistance = distance;
            this.stuckWindowStartX = observation.X;
            this.stuckWindowStartY = observation.Y;
            this.stuckWindowObservations = 1;
        }

        void RecordEdgeFailure(DateTime nowUtc, RegionMap region,
                (int, int, int) cell, double dx, double dy, double z) {
            int stepX = Math.Abs(dx) < 0.5 ? 0 : Math.Sign(dx);
            int stepY = Math.Abs(dy) < 0.5 ? 0 : Math.Sign(dy);
            if (stepX == 0 && stepY == 0) stepX = 1;
            var neighbor = (Math.Clamp(cell.Item1 + stepX, 0, 127),
                Math.Clamp(cell.Item2 + stepY, 0, 127), cell.Item3);
            if (neighbor == cell) return;
            string cooldownKey = this.lastRegionHash + ":"
                + cell + "->" + neighbor;
            if (this.lastEdgeFailureUtc.TryGetValue(cooldownKey, out var last)
                    && nowUtc - last < TimeSpan.FromSeconds(15))
                return;
            this.lastEdgeFailureUtc[cooldownKey] = nowUtc;
            if (this.lastEdgeFailureUtc.Count > 10000) {
                foreach (string staleKey in this.lastEdgeFailureUtc
                        .Where(kv => nowUtc - kv.Value > TimeSpan.FromHours(1))
                        .Select(kv => kv.Key).ToList())
                    this.lastEdgeFailureUtc.Remove(staleKey);
            }
            // 現在セル自体は悪くない。引っかかりは目標方向の
            // 隣セルと、そこへの辺に付ける。
            if (!region.Cells.TryGetValue(neighbor, out var neighborData)) {
                neighborData = new CellData { RepZ = z };
                region.Cells[neighbor] = neighborData;
            }
            neighborData.Stuck = Math.Min(neighborData.Stuck + 1, MaxCountValue);
            neighborData.LastObservedUtc = nowUtc;
            var key = (cell, neighbor);
            if (!region.Edges.TryGetValue(key, out var edge)) {
                edge = new EdgeData();
                region.Edges[key] = edge;
            }
            this.RecordPrediction(region, edge, succeeded: false, nowUtc);
            edge.Failure = Math.Min(edge.Failure + 1, MaxCountValue);
            edge.LastObservedUtc = nowUtc;
            this.edgeFailures++;
            this.BumpDaily(nowUtc, this.lastMode,
                d => d.EdgeFailure = BumpCount(d.EdgeFailure));
            // 自己修復: 通れると記録されている辺で繰り返し失敗したら
            // 成功回数を大きく減らす (家具の配置換え等で地図が
            // 嘘になったときの回復)。
            int consecutive = region.ConsecutiveFailures.GetValueOrDefault(key) + 1;
            if (consecutive >= 3 && edge.Success > 0) {
                edge.Success /= 4;
                region.ConsecutiveFailures.Remove(key);
                this.selfRepairs++;
            } else {
                region.ConsecutiveFailures[key] = consecutive;
            }
            region.Dirty = true;
        }

        // ---- 予測一致率 (設計9.6) ----

        // 記録する前の辺の状態で「地図の予測」を決め、実際の
        // 結果と突き合わせる。成功優勢なら通れると予測、
        // 失敗優勢なら通りにくいと予測、拮抗・未知は数えない。
        void RecordPrediction(RegionMap region, EdgeData edge,
                bool succeeded, DateTime nowUtc) {
            int index;
            if (edge.Success > edge.Failure) index = succeeded ? 0 : 1;
            else if (edge.Failure > edge.Success) index = succeeded ? 2 : 3;
            else return;
            string day = JstDate(nowUtc);
            if (!region.PredictionDaily.TryGetValue(day, out var counts)) {
                counts = new int[4];
                region.PredictionDaily[day] = counts;
            }
            counts[index] = Math.Min(counts[index] + 1, MaxCountValue);
            // 全リージョン合計の日別指標にも同じ件数を積む
            // (リージョン別は地図ファイル側、こちらは31日保持)。
            this.BumpDaily(nowUtc, this.lastMode, d => {
                if (index == 0) d.PassableOk = BumpCount(d.PassableOk);
                else if (index == 1) d.PassableFail = BumpCount(d.PassableFail);
                else if (index == 2) d.HardOk = BumpCount(d.HardOk);
                else d.HardFail = BumpCount(d.HardFail);
            });
        }

        static (int PassableOk, int PassableFail, int HardOk, int HardFail)
                PredictionTotals(RegionMap region, DateTime nowUtc,
                int days) {
            string cutoff = JstDate(nowUtc.AddDays(-(days - 1)));
            int a = 0, b = 0, c = 0, d = 0;
            foreach (var (day, counts) in region.PredictionDaily) {
                if (days > 0 && string.CompareOrdinal(day, cutoff) < 0)
                    continue;
                a += counts[0]; b += counts[1];
                c += counts[2]; d += counts[3];
            }
            return (a, b, c, d);
        }

        static object PredictionEntry(RegionMap region, DateTime nowUtc) {
            object Window(int days) {
                var (a, b, c, d) = PredictionTotals(region, nowUtc, days);
                return new {
                    passableOk = a, passableFail = b,
                    hardOk = c, hardFail = d,
                    passableRate = a + b == 0 ? (double?)null
                        : Math.Round((double)a / (a + b), 4),
                    hardRate = c + d == 0 ? (double?)null
                        : Math.Round((double)d / (c + d), 4),
                };
            }
            return new { last7d = Window(7), total = Window(0) };
        }

        // ---- 道選び (段階3、mode=on のときだけ呼び出し側が使う) ----

        // 引っかかった辺をしばらく避ける。地図への失敗記録とは別に、
        // その場の再計画で同じ辺をすぐ再試行しないための一時記憶。
        public void BlockEdgeTemporarily(string regionName,
                double fromX, double fromY, double towardX, double towardY,
                DateTime nowUtc) {
            lock (this.gate) {
                string? hash = this.RegionHash(regionName);
                if (hash == null) return;
                var from = CellOf(fromX, fromY, 0);
                int stepX = Math.Abs(towardX - fromX) < 0.5
                    ? 0 : Math.Sign(towardX - fromX);
                int stepY = Math.Abs(towardY - fromY) < 0.5
                    ? 0 : Math.Sign(towardY - fromY);
                if (stepX == 0 && stepY == 0) return;
                string key = hash + ":" + from.Gx + "," + from.Gy + "->"
                    + Math.Clamp(from.Gx + stepX, 0, 127) + ","
                    + Math.Clamp(from.Gy + stepY, 0, 127);
                this.blockedEdges[key] = nowUtc.AddMinutes(10);
                foreach (string stale in this.blockedEdges
                        .Where(kv => kv.Value <= nowUtc)
                        .Select(kv => kv.Key).ToList())
                    this.blockedEdges.Remove(stale);
            }
        }

        // 層をまたいだ地形 (斜面で層が切り替わる) でも使えるよう、
        // 辺とセルの実績は平面セル (gx,gy) 単位に集約して読む。
        static Dictionary<((int, int), (int, int)), (int Success, int Failure)>
                AggregateEdges(RegionMap region) {
            var result = new Dictionary<((int, int), (int, int)), (int, int)>();
            foreach (var (key, edge) in region.Edges) {
                var flat = ((key.Item1.Item1, key.Item1.Item2),
                    (key.Item2.Item1, key.Item2.Item2));
                var current = result.GetValueOrDefault(flat);
                result[flat] = (current.Item1 + edge.Success,
                    current.Item2 + edge.Failure);
            }
            return result;
        }

        static Dictionary<(int, int), (int Pass, int Stuck, double RepZ)>
                AggregateCells(RegionMap region) {
            var result = new Dictionary<(int, int), (int, int, double)>();
            foreach (var (key, cell) in region.Cells) {
                var flat = (key.Item1, key.Item2);
                var current = result.GetValueOrDefault(flat);
                int pass = current.Item1 + cell.Pass;
                double repZ = pass == 0 ? cell.RepZ
                    : (current.Item3 * current.Item1
                        + cell.RepZ * cell.Pass) / Math.Max(pass, 1);
                result[flat] = (pass, current.Item2 + cell.Stuck, repZ);
            }
            return result;
        }

        // 目標選び: 通行実績のあるセルと、その縁にある未探索セル
        // から重み付きで選ぶ。失敗優勢のセルは選ばない。
        // 候補が少なければ null (呼び出し側が従来の選び方へ倒す)。
        public (double X, double Y, double Z)? TryPickTarget(
                string regionName, Random random,
                double centerX, double centerY, double centerZ,
                double currentX, double currentY,
                double radiusMeters, bool near, DateTime nowUtc) {
            lock (this.gate) {
                string? hash = this.RegionHash(regionName);
                if (hash == null) return null;
                var region = this.GetOrLoadRegion(hash, nowUtc);
                var cells = AggregateCells(region);
                var candidates = new List<((int, int) Cell, double Weight)>();
                foreach (var (cell, data) in cells) {
                    if (data.Pass == 0 || data.Stuck > data.Pass) continue;
                    double x = cell.Item1 * CellSizeMeters + 1;
                    double y = cell.Item2 * CellSizeMeters + 1;
                    if (!IsPickable(x, y, centerX, centerY, currentX,
                            currentY, radiusMeters, near)) continue;
                    double weight = data.Pass >= 3 ? 2.0 : 1.0;
                    // 縁 (未知セルに隣接) は少し優先して探索を進める。
                    bool frontier = false;
                    for (int dx = -1; dx <= 1 && !frontier; dx++)
                        for (int dy = -1; dy <= 1; dy++) {
                            if (dx == 0 && dy == 0) continue;
                            if (!cells.ContainsKey(
                                    (cell.Item1 + dx, cell.Item2 + dy)))
                                frontier = true;
                        }
                    if (frontier) weight *= 1.5;
                    candidates.Add((cell, weight));
                    // 未探索の縁セルも低めの重みで候補に入れる。
                    for (int dx = -1; dx <= 1; dx++)
                        for (int dy = -1; dy <= 1; dy++) {
                            if (dx == 0 && dy == 0) continue;
                            var neighbor = (cell.Item1 + dx, cell.Item2 + dy);
                            if (neighbor.Item1 < 0 || neighbor.Item1 > 127
                                    || neighbor.Item2 < 0
                                    || neighbor.Item2 > 127
                                    || cells.ContainsKey(neighbor))
                                continue;
                            double nx = neighbor.Item1 * CellSizeMeters + 1;
                            double ny = neighbor.Item2 * CellSizeMeters + 1;
                            if (IsPickable(nx, ny, centerX, centerY,
                                    currentX, currentY, radiusMeters, near))
                                candidates.Add((neighbor, 0.4));
                        }
                }
                // 同じ縁セルが複数回入ることがあるので重みを合算し、
                // 上限で頭打ちにする (一点に集中させない)。
                var merged = new Dictionary<(int, int), double>();
                foreach (var (cell, weight) in candidates)
                    merged[cell] = Math.Min(
                        merged.GetValueOrDefault(cell) + weight, 3.0);
                if (merged.Count < 5) return null;
                if (this.lastPickedCell.TryGetValue(hash, out var lastCell)
                        && merged.ContainsKey(lastCell))
                    merged[lastCell] *= 0.25;
                double total = merged.Values.Sum();
                double roll = random.NextDouble() * total;
                foreach (var (cell, weight) in merged) {
                    roll -= weight;
                    if (roll > 0) continue;
                    this.targetsPickedFromMap++;
                    this.lastPickedCell[hash] = cell;
                    double z = cells.TryGetValue(cell, out var data)
                        && data.Pass > 0 ? data.RepZ : centerZ;
                    return (cell.Item1 * CellSizeMeters + 1,
                        cell.Item2 * CellSizeMeters + 1, z);
                }
                return null;
            }
        }

        static bool IsPickable(double x, double y,
                double centerX, double centerY,
                double currentX, double currentY,
                double radiusMeters, bool near) {
            if (x < 1 || x > 255 || y < 1 || y > 255) return false;
            double fromCurrent = Math.Sqrt(
                Math.Pow(x - currentX, 2) + Math.Pow(y - currentY, 2));
            if (fromCurrent < 2.0) return false;
            if (near) return fromCurrent >= 2.5 && fromCurrent <= 5.5;
            double fromCenter = Math.Sqrt(
                Math.Pow(x - centerX, 2) + Math.Pow(y - centerY, 2));
            return fromCenter <= radiusMeters;
        }

        // 既知セル上のA*。未知セルは高コスト、失敗優勢の辺は
        // さらに高コストだが通行止めにはしない (地図が嘘になって
        // いても探索と自己修復で回復できるように)。
        // 探索範囲は中心半径と開始・目標の外接に余白を足した範囲に
        // 閉じ、リージョン境界も越えない。計画できなければ null
        // (呼び出し側が直線移動へ倒す)。
        public WalkMapRoute? TryPlanRoute(string regionName,
                double startX, double startY, double startZ,
                double goalX, double goalY, double goalZ,
                double centerX, double centerY, double radiusMeters,
                DateTime nowUtc) {
            lock (this.gate) {
                string? hash = this.RegionHash(regionName);
                if (hash == null) {
                    this.routeFallbacks++;
                    this.BumpDaily(nowUtc, WalkMapMode.On,
                        d => d.RouteFallbacks = BumpCount(d.RouteFallbacks));
                    return null;
                }
                var region = this.GetOrLoadRegion(hash, nowUtc);
                var edges = AggregateEdges(region);
                var cells = AggregateCells(region);
                var start = CellOf(startX, startY, 0);
                var goal = CellOf(goalX, goalY, 0);
                if ((start.Gx, start.Gy) == (goal.Gx, goal.Gy)) {
                    this.routeFallbacks++;
                    this.BumpDaily(nowUtc, WalkMapMode.On,
                        d => d.RouteFallbacks = BumpCount(d.RouteFallbacks));
                    return null;
                }
                int margin = 3;
                int minGx = Math.Clamp(Math.Min(start.Gx,
                    Math.Min(goal.Gx,
                        (int)Math.Floor((centerX - radiusMeters)
                            / CellSizeMeters))) - margin, 0, 127);
                int maxGx = Math.Clamp(Math.Max(start.Gx,
                    Math.Max(goal.Gx,
                        (int)Math.Floor((centerX + radiusMeters)
                            / CellSizeMeters))) + margin, 0, 127);
                int minGy = Math.Clamp(Math.Min(start.Gy,
                    Math.Min(goal.Gy,
                        (int)Math.Floor((centerY - radiusMeters)
                            / CellSizeMeters))) - margin, 0, 127);
                int maxGy = Math.Clamp(Math.Max(start.Gy,
                    Math.Max(goal.Gy,
                        (int)Math.Floor((centerY + radiusMeters)
                            / CellSizeMeters))) + margin, 0, 127);

                double EdgeCost((int, int) from, (int, int) to) {
                    double distance = CellSizeMeters * Math.Sqrt(
                        Math.Pow(to.Item1 - from.Item1, 2)
                        + Math.Pow(to.Item2 - from.Item2, 2));
                    string blockKey = hash + ":" + from.Item1 + ","
                        + from.Item2 + "->" + to.Item1 + "," + to.Item2;
                    if (this.blockedEdges.TryGetValue(blockKey, out var until)
                            && until > nowUtc)
                        return distance * 50;
                    if (!edges.TryGetValue((from, to), out var stat)) {
                        // 斜めの未知辺は、角を構成する辺が失敗優勢なら
                        // 壁の角をすり抜けないよう硬く扱う。
                        if (from.Item1 != to.Item1
                                && from.Item2 != to.Item2) {
                            var corners = new[] {
                                ((from.Item1, to.Item2), to),
                                (from, (to.Item1, from.Item2)),
                                ((to.Item1, from.Item2), to),
                                (from, (from.Item1, to.Item2)),
                            };
                            foreach (var leg in corners) {
                                if (edges.TryGetValue(leg, out var legStat)
                                        && legStat.Failure > legStat.Success)
                                    return distance * 8;
                            }
                        }
                        return distance * 2.5; // 未知: 探索は許すが高め
                    }
                    if (stat.Failure > stat.Success)
                        return distance * (6 + Math.Min(stat.Failure, 10));
                    if (stat.Success > stat.Failure) return distance;
                    return distance * 2.0; // 拮抗
                }
                double Heuristic((int, int) cell) => CellSizeMeters
                    * Math.Sqrt(Math.Pow(goal.Gx - cell.Item1, 2)
                        + Math.Pow(goal.Gy - cell.Item2, 2));

                var open = new PriorityQueue<(int, int), double>();
                var cameFrom = new Dictionary<(int, int), (int, int)>();
                var costSoFar = new Dictionary<(int, int), double> {
                    [(start.Gx, start.Gy)] = 0,
                };
                open.Enqueue((start.Gx, start.Gy),
                    Heuristic((start.Gx, start.Gy)));
                int expansions = 0;
                (int, int)? reached = null;
                while (open.Count > 0) {
                    var current = open.Dequeue();
                    if (current == (goal.Gx, goal.Gy)) {
                        reached = current;
                        break;
                    }
                    if (++expansions > 4000) break;
                    for (int dx = -1; dx <= 1; dx++)
                        for (int dy = -1; dy <= 1; dy++) {
                            if (dx == 0 && dy == 0) continue;
                            var next = (current.Item1 + dx,
                                current.Item2 + dy);
                            if (next.Item1 < minGx || next.Item1 > maxGx
                                    || next.Item2 < minGy
                                    || next.Item2 > maxGy)
                                continue;
                            double cost = costSoFar[current]
                                + EdgeCost(current, next);
                            if (costSoFar.TryGetValue(next, out var known)
                                    && known <= cost)
                                continue;
                            costSoFar[next] = cost;
                            cameFrom[next] = current;
                            open.Enqueue(next, cost + Heuristic(next));
                        }
                }
                if (reached == null) {
                    this.routeFallbacks++;
                    this.BumpDaily(nowUtc, WalkMapMode.On,
                        d => d.RouteFallbacks = BumpCount(d.RouteFallbacks));
                    return null;
                }

                var path = new List<(int, int)> { reached.Value };
                while (path[^1] != (start.Gx, start.Gy))
                    path.Add(cameFrom[path[^1]]);
                path.Reverse();
                int knownEdges = 0, unknownEdges = 0, hardEdges = 0;
                for (int i = 1; i < path.Count; i++) {
                    if (!edges.TryGetValue((path[i - 1], path[i]), out var st))
                        unknownEdges++;
                    else if (st.Failure > st.Success) hardEdges++;
                    else knownEdges++;
                }
                // 方向が変わる点だけを中継点にする。最後は目標そのもの。
                var waypoints = new List<(double, double, double)>();
                for (int i = 1; i < path.Count - 1; i++) {
                    int inX = Math.Sign(path[i].Item1 - path[i - 1].Item1);
                    int inY = Math.Sign(path[i].Item2 - path[i - 1].Item2);
                    int outX = Math.Sign(path[i + 1].Item1 - path[i].Item1);
                    int outY = Math.Sign(path[i + 1].Item2 - path[i].Item2);
                    if (inX == outX && inY == outY) continue;
                    double z = cells.TryGetValue(path[i], out var cellData)
                        && cellData.Pass > 0 ? cellData.RepZ : startZ;
                    waypoints.Add((path[i].Item1 * CellSizeMeters + 1,
                        path[i].Item2 * CellSizeMeters + 1, z));
                }
                waypoints.Add((goalX, goalY, goalZ));
                // 中継点が多すぎる場合は間引く (最後は必ず残す)。
                while (waypoints.Count > 12) {
                    var thinned = new List<(double, double, double)>();
                    for (int i = 0; i < waypoints.Count; i += 2)
                        thinned.Add(waypoints[i]);
                    if (thinned[^1] != waypoints[^1])
                        thinned.Add(waypoints[^1]);
                    waypoints = thinned;
                }
                this.routesPlanned++;
                this.BumpDaily(nowUtc, WalkMapMode.On,
                    d => d.RoutesPlanned = BumpCount(d.RoutesPlanned));
                this.routeWaypoints += waypoints.Count;
                return new WalkMapRoute(waypoints, knownEdges,
                    unknownEdges, hardEdges);
            }
        }

        // ---- ソルトとハッシュ ----

        internal static string HashRegionName(byte[] salt, string regionName) {
            byte[] nameBytes = Encoding.UTF8.GetBytes(
                regionName.Trim().ToLowerInvariant());
            byte[] material = new byte[salt.Length + nameBytes.Length];
            salt.CopyTo(material, 0);
            nameBytes.CopyTo(material, salt.Length);
            return Convert.ToHexString(SHA256.HashData(material))
                .ToLowerInvariant();
        }

        string? RegionHash(string regionName) {
            if (string.IsNullOrWhiteSpace(regionName)) return null;
            if (this.hashCache.TryGetValue(regionName, out var cached))
                return cached;
            byte[]? saltBytes = this.EnsureSalt();
            if (saltBytes == null) return null;
            string hash = HashRegionName(saltBytes, regionName);
            this.hashCache[regionName] = hash;
            return hash;
        }

        byte[]? EnsureSalt() {
            if (this.salt != null) return this.salt;
            if (this.saltBlocked) return null;
            try {
                Directory.CreateDirectory(this.mapDirectory);
                if (IsSymlink(this.mapDirectory)) {
                    this.saltBlocked = true;
                    Console.WriteLine("walkmap: map directory is a symlink, "
                        + "recording disabled");
                    return null;
                }
                SetUnixMode(this.mapDirectory,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite
                    | UnixFileMode.UserExecute);
                string saltPath = Path.Combine(this.mapDirectory, ".salt");
                if (File.Exists(saltPath)) {
                    if (IsSymlink(saltPath)) {
                        this.saltBlocked = true;
                        Console.WriteLine("walkmap: salt file is a symlink, "
                            + "recording disabled");
                        return null;
                    }
                    string hex = File.ReadAllText(saltPath).Trim();
                    byte[] parsed = Convert.FromHexString(hex);
                    if (parsed.Length != 32)
                        throw new InvalidDataException("salt length");
                    this.salt = parsed;
                    return this.salt;
                }
                byte[] generated = RandomNumberGenerator.GetBytes(32);
                using (var stream = new FileStream(saltPath, FileMode.CreateNew,
                        FileAccess.Write, FileShare.None)) {
                    byte[] text = Encoding.ASCII.GetBytes(
                        Convert.ToHexString(generated).ToLowerInvariant());
                    stream.Write(text, 0, text.Length);
                }
                SetUnixMode(saltPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);
                this.salt = generated;
                return this.salt;
            } catch (Exception ex) {
                // ソルトが読めない/壊れている間は記録しない
                // (勝手に作り直すと既存の地図が孤児になる)。
                this.saltBlocked = true;
                Console.WriteLine("walkmap: salt unavailable, recording disabled: "
                    + ex.GetType().Name);
                return null;
            }
        }

        static bool IsSymlink(string path) {
            try {
                return new FileInfo(path).LinkTarget != null
                    || new DirectoryInfo(path).LinkTarget != null;
            } catch {
                return false;
            }
        }

        static void SetUnixMode(string path, UnixFileMode mode) {
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) {
                try { File.SetUnixFileMode(path, mode); } catch { }
            }
        }

        // ---- 読み込み ----

        RegionMap GetOrLoadRegion(string hash, DateTime nowUtc) {
            if (this.regions.TryGetValue(hash, out var existing))
                return existing;
            var region = new RegionMap();
            this.regions[hash] = region;
            string path = Path.Combine(this.mapDirectory, hash + ".json");
            try {
                if (!File.Exists(path)) return region;
                if (IsSymlink(path)) {
                    region.SaveBlocked = true;
                    Console.WriteLine("walkmap: map file is a symlink, "
                        + "saving disabled for one region");
                    return region;
                }
                var info = new FileInfo(path);
                region.FileBytes = info.Length;
                if (info.Length > MaxMapFileBytes)
                    throw new InvalidDataException("map file too large");
                string json = File.ReadAllText(path);
                this.ParseRegion(region, json, nowUtc);
                this.PruneRegion(region);
            } catch (Exception ex) {
                // 壊れた地図は退避して保存停止の作法に揃える。
                // 退避できれば空の地図から再開し、できなければ
                // 上書きせず保存を止める。
                region.Cells.Clear();
                region.Edges.Clear();
                if (CorruptJsonGuard.TryQuarantine(path, "WalkMap",
                        ex.GetType().Name)) {
                    region.SaveBlocked = false;
                    region.FileBytes = 0;
                } else {
                    region.SaveBlocked = true;
                }
            }
            return region;
        }

        void ParseRegion(RegionMap region, string json, DateTime nowUtc) {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("cells", out var cells)
                    || cells.ValueKind != JsonValueKind.Array
                    || !root.TryGetProperty("edges", out var edges)
                    || edges.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("walkmap structure");
            // 総数の上限を先に見る (改ざんファイルでメモリを圧迫させない)。
            if (cells.GetArrayLength() > MaxCellsPerRegion * 4
                    || edges.GetArrayLength() > MaxEdgesPerRegion * 4)
                throw new InvalidDataException("walkmap too many entries");
            if (root.TryGetProperty("decayedAtUtc", out var decayed)
                    && decayed.ValueKind == JsonValueKind.String
                    && TryParseDate(decayed.GetString(), nowUtc, out var decayedAt))
                region.DecayedAtUtc = decayedAt;
            foreach (var element in cells.EnumerateArray()) {
                if (!TryReadCellKey(element, "", out var key)) continue;
                if (!TryReadCount(element, "pass", out int pass)
                        || !TryReadCount(element, "stuck", out int stuck))
                    continue;
                if (!element.TryGetProperty("lastObservedUtc", out var last)
                        || last.ValueKind != JsonValueKind.String
                        || !TryParseDate(last.GetString(), nowUtc, out var lastAt))
                    continue;
                double repZ = 0;
                if (element.TryGetProperty("repZ", out var repZElement)
                        && repZElement.TryGetDouble(out double parsedZ))
                    repZ = parsedZ;
                if (repZ < -100 || repZ > 1200) continue;
                region.Cells[key] = new CellData {
                    Pass = pass, Stuck = stuck,
                    LastObservedUtc = lastAt, RepZ = repZ,
                };
            }
            if (root.TryGetProperty("predictionDaily", out var prediction)
                    && prediction.ValueKind == JsonValueKind.Array
                    && prediction.GetArrayLength() <= 31) {
                foreach (var element in prediction.EnumerateArray()) {
                    if (!element.TryGetProperty("date", out var dateElement)
                            || dateElement.ValueKind != JsonValueKind.String)
                        continue;
                    string day = dateElement.GetString() ?? "";
                    DateTime jstToday = DateTime.ParseExact(
                        JstDate(nowUtc), "yyyy-MM-dd", null);
                    if (!DateTime.TryParseExact(day, "yyyy-MM-dd", null,
                            System.Globalization.DateTimeStyles.None,
                            out var parsedDay)
                            || parsedDay > jstToday.AddDays(1)
                            || parsedDay < jstToday.AddDays(-31))
                        continue;
                    var counts = new int[4];
                    bool valid = true;
                    string[] names = { "passableOk", "passableFail",
                        "hardOk", "hardFail" };
                    for (int i = 0; i < names.Length; i++) {
                        if (!TryReadCount(element, names[i], out counts[i]))
                            valid = false;
                    }
                    if (valid) region.PredictionDaily[day] = counts;
                }
            }
            foreach (var element in edges.EnumerateArray()) {
                if (!TryReadCellKey(element, "f", out var from)
                        || !TryReadCellKey(element, "t", out var to)
                        || from == to)
                    continue;
                if (!TryReadCount(element, "success", out int success)
                        || !TryReadCount(element, "failure", out int failure))
                    continue;
                if (!element.TryGetProperty("lastObservedUtc", out var last)
                        || last.ValueKind != JsonValueKind.String
                        || !TryParseDate(last.GetString(), nowUtc, out var lastAt))
                    continue;
                region.Edges[(from, to)] = new EdgeData {
                    Success = success, Failure = failure,
                    LastObservedUtc = lastAt,
                };
            }
        }

        static bool TryReadCellKey(JsonElement element, string prefix,
                out (int, int, int) key) {
            key = default;
            if (!element.TryGetProperty(prefix + "x", out var xElement)
                    || !xElement.TryGetInt32(out int gx)
                    || !element.TryGetProperty(prefix + "y", out var yElement)
                    || !yElement.TryGetInt32(out int gy)
                    || !element.TryGetProperty(prefix + "layer", out var layerElement)
                    || !layerElement.TryGetInt32(out int layer))
                return false;
            if (gx < 0 || gx > 127 || gy < 0 || gy > 127
                    || layer < -20 || layer > 400)
                return false;
            key = (gx, gy, layer);
            return true;
        }

        static bool TryReadCount(JsonElement element, string name, out int value) {
            value = 0;
            return element.TryGetProperty(name, out var countElement)
                && countElement.TryGetInt32(out value)
                && value >= 0 && value <= MaxCountValue;
        }

        static bool TryParseDate(string? text, DateTime nowUtc, out DateTime value) {
            value = DateTime.MinValue;
            if (!DateTime.TryParse(text, null,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var parsed))
                return false;
            value = parsed.ToUniversalTime();
            return value >= new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                && value <= nowUtc.AddDays(1);
        }

        // 容量上限: 古くて回数の少ないものから捨てる。
        void PruneRegion(RegionMap region) {
            if (region.Cells.Count > MaxCellsPerRegion) {
                foreach (var key in region.Cells
                        .OrderBy(kv => kv.Value.Pass + kv.Value.Stuck)
                        .ThenBy(kv => kv.Value.LastObservedUtc)
                        .Take(region.Cells.Count - MaxCellsPerRegion)
                        .Select(kv => kv.Key).ToList())
                    region.Cells.Remove(key);
                region.Dirty = true;
            }
            if (region.Edges.Count > MaxEdgesPerRegion) {
                foreach (var key in region.Edges
                        .OrderBy(kv => kv.Value.Success + kv.Value.Failure)
                        .ThenBy(kv => kv.Value.LastObservedUtc)
                        .Take(region.Edges.Count - MaxEdgesPerRegion)
                        .Select(kv => kv.Key).ToList())
                    region.Edges.Remove(key);
                region.Dirty = true;
            }
        }

        // ---- 保存 ----

        void SaveDirtyRegions(DateTime nowUtc, WalkMapConfig config) {
            bool anyDirty = this.regions.Values.Any(r => r.Dirty && !r.SaveBlocked);
            if (!anyDirty && this.regions.Count == 0) return;
            if (this.EnsureSalt() == null) return;
            foreach (var (hash, region) in this.regions.ToList()) {
                if (!region.Dirty || region.SaveBlocked) continue;
                try {
                    this.ApplyDecayAndRetention(region, nowUtc, config);
                    this.PruneRegion(region);
                    this.SaveRegion(hash, region, nowUtc);
                    region.Dirty = false;
                } catch (Exception ex) {
                    Console.WriteLine("walkmap: region save failed: "
                        + ex.GetType().Name);
                }
            }
            this.PruneRegionFiles();
        }

        void ApplyDecayAndRetention(RegionMap region, DateTime nowUtc,
                WalkMapConfig config) {
            // 時間減衰: 30日ごとに回数を半分へ丸める圧縮を保存時に行う。
            if (region.DecayedAtUtc == DateTime.MinValue)
                region.DecayedAtUtc = nowUtc;
            while (nowUtc - region.DecayedAtUtc >= TimeSpan.FromDays(30)) {
                foreach (var cell in region.Cells.Values) {
                    cell.Pass /= 2;
                    cell.Stuck /= 2;
                }
                foreach (var edge in region.Edges.Values) {
                    edge.Success /= 2;
                    edge.Failure /= 2;
                }
                region.DecayedAtUtc = region.DecayedAtUtc.AddDays(30);
            }
            string predictionCutoff = JstDate(nowUtc.AddDays(-14));
            foreach (string day in region.PredictionDaily.Keys
                    .Where(day => string.CompareOrdinal(
                        day, predictionCutoff) < 0).ToList())
                region.PredictionDaily.Remove(day);
            var cutoff = nowUtc.AddDays(-config.RetentionDays);
            foreach (var key in region.Cells
                    .Where(kv => kv.Value.LastObservedUtc < cutoff)
                    .Select(kv => kv.Key).ToList())
                region.Cells.Remove(key);
            foreach (var key in region.Edges
                    .Where(kv => kv.Value.LastObservedUtc < cutoff)
                    .Select(kv => kv.Key).ToList())
                region.Edges.Remove(key);
        }

        void SaveRegion(string hash, RegionMap region, DateTime nowUtc) {
            string path = Path.Combine(this.mapDirectory, hash + ".json");
            string tmp = path + ".tmp";
            if (IsSymlink(path) || IsSymlink(tmp)) {
                region.SaveBlocked = true;
                Console.WriteLine("walkmap: map file is a symlink, "
                    + "saving disabled for one region");
                return;
            }
            var data = new {
                version = 1,
                decayedAtUtc = region.DecayedAtUtc.ToString("o"),
                cells = region.Cells.Select(kv => new {
                    x = kv.Key.Item1, y = kv.Key.Item2, layer = kv.Key.Item3,
                    pass = kv.Value.Pass, stuck = kv.Value.Stuck,
                    lastObservedUtc = kv.Value.LastObservedUtc.ToString("o"),
                    repZ = Math.Round(kv.Value.RepZ, 2),
                }).ToList(),
                edges = region.Edges.Select(kv => new {
                    fx = kv.Key.Item1.Item1, fy = kv.Key.Item1.Item2,
                    flayer = kv.Key.Item1.Item3,
                    tx = kv.Key.Item2.Item1, ty = kv.Key.Item2.Item2,
                    tlayer = kv.Key.Item2.Item3,
                    success = kv.Value.Success, failure = kv.Value.Failure,
                    lastObservedUtc = kv.Value.LastObservedUtc.ToString("o"),
                }).ToList(),
                predictionDaily = region.PredictionDaily
                    .OrderBy(kv => kv.Key)
                    .Select(kv => new {
                        date = kv.Key,
                        passableOk = kv.Value[0],
                        passableFail = kv.Value[1],
                        hardOk = kv.Value[2],
                        hardFail = kv.Value[3],
                    }).ToList(),
            };
            Directory.CreateDirectory(this.mapDirectory);
            File.WriteAllText(tmp, JsonSerializer.Serialize(data));
            SetUnixMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(tmp, path, true);
            SetUnixMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            region.FileBytes = new FileInfo(path).Length;
        }

        // リージョン数の上限。古くて小さいファイルから捨てる。
        // ハッシュ名のファイルだけが対象 (ソルト・退避ファイルは除く)。
        void PruneRegionFiles() {
            try {
                if (!Directory.Exists(this.mapDirectory)) return;
                var files = Directory.GetFiles(this.mapDirectory, "*.json")
                    .Where(f => IsHashFileName(Path.GetFileName(f)))
                    .Select(f => new FileInfo(f))
                    .OrderBy(f => f.LastWriteTimeUtc)
                    .ThenBy(f => f.Length)
                    .ToList();
                int excess = files.Count - MaxRegions;
                for (int i = 0; i < excess; i++) {
                    string hash = Path.GetFileNameWithoutExtension(files[i].Name);
                    if (hash == this.lastRegionHash) continue;
                    if (IsSymlink(files[i].FullName)) continue;
                    files[i].Delete();
                    this.regions.Remove(hash);
                }
            } catch (Exception ex) {
                Console.WriteLine("walkmap: region prune failed: "
                    + ex.GetType().Name);
            }
        }

        static bool IsHashFileName(string fileName) {
            string name = Path.GetFileNameWithoutExtension(fileName);
            return name.Length == 64
                && name.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
        }

        // ---- 日別指標の永続化 ----
        // 地図と同じ作法: 壊れたJSONは退避、権限600、原子的保存、
        // シンボリックリンク先は読み書きしない。保存停止中も
        // 稼働は止めず、メモリ上の指標は集計に出し続ける。

        void PruneDaily(DateTime nowUtc) {
            string cutoff = JstDate(
                nowUtc.AddDays(-(DailyRetentionDays - 1)));
            foreach (string date in this.dailyMetrics.Keys
                    .Where(date => string.CompareOrdinal(date, cutoff) < 0)
                    .ToList()) {
                this.dailyMetrics.Remove(date);
                this.dailyDirty = true;
            }
        }

        void LoadDailyMetrics(DateTime nowUtc) {
            if (this.dailyLoaded) return;
            this.dailyLoaded = true;
            try {
                if (!File.Exists(this.dailyMetricsPath)) return;
                if (IsSymlink(this.dailyMetricsPath)
                        || IsSymlink(this.mapDirectory)) {
                    this.dailySaveBlocked = true;
                    Console.WriteLine("walkmap: daily metrics path is a "
                        + "symlink, daily saving disabled");
                    return;
                }
                var info = new FileInfo(this.dailyMetricsPath);
                if (info.Length > MaxDailyFileBytes)
                    throw new InvalidDataException("daily metrics too large");
                this.ParseDailyMetrics(
                    File.ReadAllText(this.dailyMetricsPath), nowUtc);
            } catch (Exception ex) {
                this.dailyMetrics.Clear();
                if (CorruptJsonGuard.TryQuarantine(this.dailyMetricsPath,
                        "WalkMapDaily", ex.GetType().Name)) {
                    this.dailySaveBlocked = false;
                } else {
                    this.dailySaveBlocked = true;
                }
            }
        }

        void ParseDailyMetrics(string json, DateTime nowUtc) {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("daily", out var daily)
                    || daily.ValueKind != JsonValueKind.Array
                    || daily.GetArrayLength() > DailyRetentionDays * 2)
                throw new InvalidDataException("daily metrics structure");
            DateTime jstToday = DateTime.ParseExact(
                JstDate(nowUtc), "yyyy-MM-dd", null);
            string[] countNames = {
                "stuck", "loiterMoves", "loiterReached",
                "routesPlanned", "routeFallbacks",
                "routeAbandoned", "routeCompleted",
                "edgeSuccess", "edgeFailure",
                "passableOk", "passableFail", "hardOk", "hardFail",
            };
            foreach (var element in daily.EnumerateArray()) {
                if (element.ValueKind != JsonValueKind.Object
                        || !element.TryGetProperty("date", out var dateElement)
                        || dateElement.ValueKind != JsonValueKind.String)
                    continue;
                string date = dateElement.GetString() ?? "";
                if (!DateTime.TryParseExact(date, "yyyy-MM-dd", null,
                        System.Globalization.DateTimeStyles.None,
                        out var parsedDate)
                        || parsedDate > jstToday.AddDays(1)
                        || parsedDate < jstToday.AddDays(
                            -(DailyRetentionDays - 1)))
                    continue;
                string mode = element.TryGetProperty("mode", out var modeElement)
                        && modeElement.ValueKind == JsonValueKind.String
                    ? modeElement.GetString() ?? "" : "";
                if (mode != "shadow" && mode != "on") continue;
                var counts = new int[countNames.Length];
                bool valid = true;
                for (int i = 0; i < countNames.Length; i++) {
                    if (!TryReadCount(element, countNames[i], out counts[i]))
                        valid = false;
                }
                if (!valid) continue;
                var metrics = new DailyMetrics {
                    Mode = mode,
                    Stuck = counts[0], LoiterMoves = counts[1],
                    LoiterReached = counts[2],
                    RoutesPlanned = counts[3], RouteFallbacks = counts[4],
                    RouteAbandoned = counts[5], RouteCompleted = counts[6],
                    EdgeSuccess = counts[7], EdgeFailure = counts[8],
                    PassableOk = counts[9], PassableFail = counts[10],
                    HardOk = counts[11], HardFail = counts[12],
                };
                if (element.TryGetProperty("coverageByRole", out var coverage)
                        && coverage.ValueKind == JsonValueKind.Object) {
                    foreach (var role in coverage.EnumerateObject()) {
                        if (metrics.CoverageByRole.Count
                                >= MaxCoverageRolesPerDay)
                            break;
                        if (!IsValidRoleName(role.Name)
                                || role.Value.ValueKind
                                    != JsonValueKind.Object
                                || !role.Value.TryGetProperty(
                                    "coverageRadius", out var radius)
                                || !radius.TryGetDouble(out double radiusValue)
                                || radiusValue < 0 || radiusValue > 1
                                || !role.Value.TryGetProperty(
                                    "coverageReliableRadius", out var reliable)
                                || !reliable.TryGetDouble(
                                    out double reliableValue)
                                || reliableValue < 0 || reliableValue > 1)
                            continue;
                        metrics.CoverageByRole[role.Name] =
                            (radiusValue, reliableValue);
                    }
                }
                this.dailyMetrics[date] = metrics;
            }
        }

        static bool IsValidRoleName(string name) =>
            name.Length is >= 1 and <= 64
            && !name.Any(c => char.IsControl(c) || c == '/' || c == '\\');

        // 集計と永続化で同じ形を使う。
        List<object> BuildDailyEntries() =>
            this.dailyMetrics.OrderBy(kv => kv.Key).Select(kv => (object)new {
                date = kv.Key,
                mode = kv.Value.Mode,
                stuck = kv.Value.Stuck,
                loiterMoves = kv.Value.LoiterMoves,
                loiterReached = kv.Value.LoiterReached,
                routesPlanned = kv.Value.RoutesPlanned,
                routeFallbacks = kv.Value.RouteFallbacks,
                routeAbandoned = kv.Value.RouteAbandoned,
                routeCompleted = kv.Value.RouteCompleted,
                edgeSuccess = kv.Value.EdgeSuccess,
                edgeFailure = kv.Value.EdgeFailure,
                passableOk = kv.Value.PassableOk,
                passableFail = kv.Value.PassableFail,
                hardOk = kv.Value.HardOk,
                hardFail = kv.Value.HardFail,
                coverageByRole = kv.Value.CoverageByRole
                    .OrderBy(role => role.Key)
                    .ToDictionary(role => role.Key, role => (object)new {
                        coverageRadius = role.Value.CoverageRadius,
                        coverageReliableRadius =
                            role.Value.CoverageReliableRadius,
                    }),
            }).ToList();

        void SaveDailyMetrics(DateTime nowUtc) {
            if (!this.dailyDirty || this.dailySaveBlocked) return;
            try {
                if (IsSymlink(this.mapDirectory)) {
                    this.dailySaveBlocked = true;
                    Console.WriteLine("walkmap: map directory is a symlink, "
                        + "daily saving disabled");
                    return;
                }
                this.PruneDaily(nowUtc);
                string json = JsonSerializer.Serialize(new {
                    version = 1,
                    daily = this.BuildDailyEntries(),
                }, new JsonSerializerOptions {
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder
                        .UnsafeRelaxedJsonEscaping,
                });
                if (Encoding.UTF8.GetByteCount(json) > MaxDailyFileBytes) {
                    this.dailySaveBlocked = true;
                    Console.WriteLine("walkmap: daily metrics too large, "
                        + "daily saving disabled");
                    return;
                }
                Directory.CreateDirectory(this.mapDirectory);
                SetUnixMode(this.mapDirectory,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite
                    | UnixFileMode.UserExecute);
                string tmp = this.dailyMetricsPath + ".tmp";
                if (IsSymlink(this.dailyMetricsPath) || IsSymlink(tmp)) {
                    this.dailySaveBlocked = true;
                    Console.WriteLine("walkmap: daily metrics path is a "
                        + "symlink, daily saving disabled");
                    return;
                }
                File.WriteAllText(tmp, json);
                SetUnixMode(tmp,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);
                File.Move(tmp, this.dailyMetricsPath, true);
                SetUnixMode(this.dailyMetricsPath,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite);
                this.dailyDirty = false;
            } catch (Exception ex) {
                // 一時的な失敗では保存停止に固定せず、次周期に再試行。
                Console.WriteLine("walkmap: daily metrics save failed: "
                    + ex.GetType().Name);
            }
        }

        // ---- 集計スナップショット ----

        void WriteSnapshot(DateTime nowUtc, WalkMapConfig config,
                WalkMapObservation? observation,
                IReadOnlyList<WalkMapRolePlace> rolePlaces) {
            // 日別指標は mode=off でも過去分を表示する
            // (off の日自体は記録しない)。読み込みだけ行い、
            // ファイルが無ければ何も作らない。
            this.LoadDailyMetrics(nowUtc);
            this.PruneDaily(nowUtc);
            var regionEntries = new List<object>();
            long totalBytes = 0;
            bool anySaveBlocked = this.saltBlocked || this.dailySaveBlocked;
            if (config.Mode != WalkMapMode.Off && this.EnsureSalt() != null) {
                // 役割の対応付け。リージョン名はハッシュ照合のみ。
                var rolesByHash = new Dictionary<string, WalkMapRolePlace>();
                foreach (var place in rolePlaces) {
                    string? hash = this.RegionHash(place.Sim);
                    if (hash != null && !rolesByHash.ContainsKey(hash))
                        rolesByHash[hash] = place;
                }
                string? currentHash = observation != null
                    ? this.RegionHash(observation.RegionName) : null;
                // 対象: 現在地・巡回地点・既存の地図ファイル。
                var hashes = new HashSet<string>(rolesByHash.Keys);
                if (currentHash != null) hashes.Add(currentHash);
                if (Directory.Exists(this.mapDirectory)) {
                    foreach (string file in Directory.GetFiles(
                            this.mapDirectory, "*.json")) {
                        string name = Path.GetFileName(file);
                        if (IsHashFileName(name))
                            hashes.Add(Path.GetFileNameWithoutExtension(name));
                    }
                }
                // 役割名の決定。同じ役割が複数あれば連番を付ける。
                var labels = new Dictionary<string, string>();
                var labelCounts = new Dictionary<string, int>();
                string BaseLabel(string hash) {
                    bool isCurrent = hash == currentHash;
                    if (rolesByHash.TryGetValue(hash, out var place))
                        return isCurrent
                            ? "現在地＝" + place.Role : place.Role;
                    return isCurrent ? "現在地" : "その他";
                }
                foreach (string hash in hashes) {
                    string baseLabel = BaseLabel(hash);
                    labelCounts[baseLabel] =
                        labelCounts.GetValueOrDefault(baseLabel) + 1;
                }
                var labelSeen = new Dictionary<string, int>();
                // 現在地・巡回地点を先に、その他は最終観測の新しい順。
                var ordered = hashes
                    .Select(hash => (Hash: hash,
                        Region: this.GetOrLoadRegion(hash, nowUtc)))
                    .OrderByDescending(entry => entry.Hash == currentHash)
                    .ThenByDescending(entry => rolesByHash.ContainsKey(entry.Hash))
                    .ThenByDescending(entry => LastObservedOf(entry.Region))
                    .ToList();
                int cellBudget = 10000;
                foreach (var (hash, region) in ordered) {
                    string baseLabel = BaseLabel(hash);
                    string label = baseLabel;
                    if (labelCounts[baseLabel] > 1) {
                        int seen = labelSeen.GetValueOrDefault(baseLabel) + 1;
                        labelSeen[baseLabel] = seen;
                        label = baseLabel + seen;
                    }
                    labels[hash] = label;
                    double centerX, centerY, centerZ;
                    if (rolesByHash.TryGetValue(hash, out var place)) {
                        centerX = place.X; centerY = place.Y; centerZ = place.Z;
                    } else if (hash == currentHash && observation != null) {
                        centerX = observation.CenterX;
                        centerY = observation.CenterY;
                        centerZ = observation.CenterZ;
                    } else if (region.Cells.Count > 0) {
                        centerX = region.Cells.Keys.Average(k => k.Item1 * 2 + 1);
                        centerY = region.Cells.Keys.Average(k => k.Item2 * 2 + 1);
                        centerZ = region.Cells.Values.Average(c => c.RepZ);
                    } else {
                        centerX = 128; centerY = 128; centerZ = 0;
                    }
                    var (entry, coverageRadius, coverageReliableRadius) =
                        this.BuildRegionEntry(nowUtc, region, label,
                            centerX, centerY, centerZ, ref cellBudget);
                    regionEntries.Add(entry);
                    // 被覆率の推移: 役割名ごとのその日最後の値。
                    // 「現在地＝巡回地点」は現在かどうかで系列が
                    // 割れないよう「巡回地点」として記録する。
                    var daily = this.EnsureDaily(nowUtc, config.Mode);
                    if (daily != null) {
                        string roleKey = label.StartsWith("現在地＝")
                            ? label.Substring("現在地＝".Length) : label;
                        var coverage = (coverageRadius,
                            coverageReliableRadius);
                        if (daily.CoverageByRole.TryGetValue(
                                    roleKey, out var previous)
                                && previous == coverage) {
                            // 変化なし。保存を繰り返さない。
                        } else if (daily.CoverageByRole.ContainsKey(roleKey)
                                || daily.CoverageByRole.Count
                                    < MaxCoverageRolesPerDay) {
                            daily.CoverageByRole[roleKey] = coverage;
                            this.dailyDirty = true;
                        }
                    }
                    totalBytes += region.FileBytes;
                    anySaveBlocked |= region.SaveBlocked;
                }
            }
            var snapshot = new {
                generatedAtUtc = nowUtc.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                mode = config.Mode.ToString().ToLowerInvariant(),
                // shadow は記録のみ。on は道選びにも使う (段階3)。
                recordOnly = config.Mode != WalkMapMode.On,
                currentRadiusMeters = CurrentRadiusMeters,
                radiusLimitMeters = config.RadiusLimitMeters,
                expand = config.Expand,
                mapsLookup = config.MapsLookup,
                retentionDays = config.RetentionDays,
                saveBlocked = anySaveBlocked,
                dailyMetricsSaveBlocked = this.dailySaveBlocked,
                regionCount = regionEntries.Count,
                capacity = new {
                    regionLimit = MaxRegions,
                    cellLimitPerRegion = MaxCellsPerRegion,
                    edgeLimitPerRegion = MaxEdgesPerRegion,
                    totalMapBytes = totalBytes,
                },
                regions = regionEntries,
                // 日別指標 (JST、直近31日、古い順)。
                daily = this.BuildDailyEntries(),
            };
            Directory.CreateDirectory(Path.GetDirectoryName(this.snapshotPath)!);
            string tmp = this.snapshotPath + ".tmp";
            if (IsSymlink(this.snapshotPath) || IsSymlink(tmp)) {
                Console.WriteLine("walkmap: snapshot path is a symlink, "
                    + "snapshot skipped");
                return;
            }
            File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot,
                new JsonSerializerOptions {
                    WriteIndented = true,
                    // 役割名 (現在地・巡回地点など) を読める形で出す。
                    Encoder = System.Text.Encodings.Web.JavaScriptEncoder
                        .UnsafeRelaxedJsonEscaping,
                }));
            SetUnixMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(tmp, this.snapshotPath, true);
            SetUnixMode(this.snapshotPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        static DateTime LastObservedOf(RegionMap region) =>
            region.Cells.Count == 0 ? DateTime.MinValue
                : region.Cells.Values.Max(c => c.LastObservedUtc);

        (object Entry, double CoverageRadius,
                double CoverageReliableRadius) BuildRegionEntry(
                DateTime nowUtc, RegionMap region, string label,
                double centerX, double centerY, double centerZ,
                ref int cellBudget) {
            int centerLayer = (int)Math.Floor(centerZ / LayerSizeMeters);
            // 被覆率の主指標: 現在半径内のマスのうち観測済みの割合。
            int possible = 0, observed = 0, reliableInRadius = 0;
            for (int gx = 0; gx < 128; gx++) {
                for (int gy = 0; gy < 128; gy++) {
                    double cellCenterX = gx * CellSizeMeters + 1;
                    double cellCenterY = gy * CellSizeMeters + 1;
                    double dx = cellCenterX - centerX;
                    double dy = cellCenterY - centerY;
                    if (Math.Sqrt(dx * dx + dy * dy) > CurrentRadiusMeters)
                        continue;
                    possible++;
                    if (region.Cells.TryGetValue((gx, gy, centerLayer),
                            out var cell)
                            && (cell.Pass > 0 || cell.Stuck > 0)) {
                        observed++;
                        if (IsReliable(cell, nowUtc)) reliableInRadius++;
                    }
                }
            }
            int reliableCells = region.Cells.Values.Count(c => IsReliable(c, nowUtc));
            int within24h = region.Cells.Values.Count(
                c => nowUtc - c.LastObservedUtc <= TimeSpan.FromHours(24));
            int within7d = region.Cells.Values.Count(
                c => nowUtc - c.LastObservedUtc > TimeSpan.FromHours(24)
                    && nowUtc - c.LastObservedUtc <= TimeSpan.FromDays(7));
            int older = region.Cells.Count - within24h - within7d;
            long totalSuccess = region.Edges.Values.Sum(e => (long)e.Success);
            long totalFailure = region.Edges.Values.Sum(e => (long)e.Failure);
            int successDominant = region.Edges.Values.Count(e => e.Success > e.Failure);
            int failureDominant = region.Edges.Values.Count(e => e.Failure > e.Success);
            int balanced = region.Edges.Count - successDominant - failureDominant;
            var topFailures = region.Edges.Values
                .Select(e => e.Failure).Where(f => f > 0)
                .OrderByDescending(f => f).Take(5).ToList();
            DateTime lastObserved = LastObservedOf(region);
            // 描画用セル一覧。最終観測は日付までに粗くする。
            int take = Math.Min(Math.Min(region.Cells.Count, 5000), cellBudget);
            var cellList = region.Cells
                .OrderByDescending(kv => kv.Value.LastObservedUtc)
                .Take(take)
                .Select(kv => new {
                    x = kv.Key.Item1, y = kv.Key.Item2, layer = kv.Key.Item3,
                    pass = kv.Value.Pass, stuck = kv.Value.Stuck,
                    lastObservedDate = kv.Value.LastObservedUtc
                        .ToString("yyyy-MM-dd"),
                }).ToList();
            cellBudget -= cellList.Count;
            var centerCell = CellOf(centerX, centerY, centerZ);
            double coverageRadius = possible == 0 ? 0
                : Math.Round((double)observed / possible, 4);
            double coverageReliableRadius = possible == 0 ? 0
                : Math.Round((double)reliableInRadius / possible, 4);
            return (new {
                role = label,
                cells = region.Cells.Count,
                edges = region.Edges.Count,
                coverageRadius,
                coverageReliableRadius,
                coverageOverall = Math.Round(
                    (double)region.Cells.Count / (128.0 * 128.0), 6),
                reliableCells,
                reliableRatio = region.Cells.Count == 0 ? 0
                    : Math.Round((double)reliableCells / region.Cells.Count, 4),
                totalSuccess,
                totalFailure,
                successDominantEdges = successDominant,
                failureDominantEdges = failureDominant,
                balancedEdges = balanced,
                topFailureCounts = topFailures,
                freshness = new { within24h, within7d, older },
                lastObservedDate = lastObserved == DateTime.MinValue
                    ? null : lastObserved.ToString("yyyy-MM-dd"),
                centerCell = new {
                    x = centerCell.Gx, y = centerCell.Gy,
                    layer = centerCell.Layer,
                },
                prediction = PredictionEntry(region, nowUtc),
                fileBytes = region.FileBytes,
                saveBlocked = region.SaveBlocked,
                cellListTruncated = cellList.Count < region.Cells.Count,
                cellList,
            }, coverageRadius, coverageReliableRadius);
        }

        // 信頼できる観測済み: 回数が十分で、古すぎないセル。
        static bool IsReliable(CellData cell, DateTime nowUtc) =>
            cell.Pass >= 3
            && nowUtc - cell.LastObservedUtc <= TimeSpan.FromDays(30);

        void WriteDiagnostic(WalkMapConfig config) {
            int cells = this.regions.Values.Sum(r => r.Cells.Count);
            int edges = this.regions.Values.Sum(r => r.Edges.Count);
            bool saveBlocked = this.saltBlocked
                || this.regions.Values.Any(r => r.SaveBlocked);
            string skipped = this.skippedReasons.Count == 0 ? "-"
                : string.Join(" ", this.skippedReasons.OrderBy(kv => kv.Key)
                    .Select(kv => kv.Key + "=" + kv.Value));
            Console.WriteLine("walkmap: mode="
                + config.Mode.ToString().ToLowerInvariant()
                + " regions=" + this.regions.Count
                + " cells=" + cells + " edges=" + edges
                + " observed=" + this.observedCount
                + " crossings=" + this.cellCrossings
                + " edgeSuccess=" + this.edgeSuccesses
                + " edgeFailure=" + this.edgeFailures
                + " selfRepair=" + this.selfRepairs
                + " jumps=" + this.jumpsDiscarded
                + " saveBlocked=" + saveBlocked
                + " routes=" + this.routesPlanned
                + " routeFallbacks=" + this.routeFallbacks
                + " routeWaypoints=" + this.routeWaypoints
                + " mapTargets=" + this.targetsPickedFromMap
                + " dailyDays=" + this.dailyMetrics.Count
                + " dailySaveBlocked=" + this.dailySaveBlocked
                + " skipped " + skipped);
            this.observedCount = 0;
            this.cellCrossings = 0;
            this.edgeSuccesses = 0;
            this.edgeFailures = 0;
            this.selfRepairs = 0;
            this.jumpsDiscarded = 0;
            this.routesPlanned = 0;
            this.routeFallbacks = 0;
            this.routeWaypoints = 0;
            this.targetsPickedFromMap = 0;
            this.skippedReasons.Clear();
        }
    }
}
