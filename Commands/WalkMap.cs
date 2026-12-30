using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SecondBot.Client {
    // 歩ける場所の地図 (issue #208、段階1+2)。
    //
    // 段階1 (LoiterAvoidance): 地図なしの引っかかり回避。
    // 引っかかった方向をそのうろうろの間だけ覚えて避け、
    // 次の目標は近めに選び直し、逃げは逆向きだけでなく左右も試す。
    //
    // 段階2 (WalkMapRecorder): shadow記録と集計出力。
    // うろうろ歩行中に2m格子セルと向き付き辺の成功/失敗を覚えるが、
    // 道選びには使わない (mode=on でも今回は記録のみ。道選びは段階3)。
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
        // 安全上限60でも止める。今回は範囲拡大自体が未実装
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
                                ? " note=record-only (route choice is a later stage)" : ""));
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
        static readonly TimeSpan ObserveInterval = TimeSpan.FromSeconds(1.5);
        static readonly TimeSpan SaveInterval = TimeSpan.FromMinutes(3);
        static readonly TimeSpan SnapshotInterval = TimeSpan.FromMinutes(3);
        static readonly TimeSpan DiagnosticInterval = TimeSpan.FromMinutes(30);
        // 歩行としてあり得る速さの上限。これを超える跳び
        // (テレポート・落下・押し出し) は区切りとして捨てる。
        const double MaxWalkSpeed = 6.0;

        readonly string mapDirectory;
        readonly string snapshotPath;
        readonly object gate = new object();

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
            public bool Dirty;
            public bool SaveBlocked;
            public long FileBytes;
        }

        public WalkMapRecorder(string memoryDirectory, string logDirectory) {
            this.mapDirectory = Path.Combine(memoryDirectory, "walkmap");
            this.snapshotPath = Path.Combine(logDirectory, "walkmap.json");
        }

        internal string SnapshotPath => this.snapshotPath;
        internal string MapDirectory => this.mapDirectory;

        // 1秒タイマーから呼ばれる。内部で間引く。
        // 失敗してもBOTは止めず、例外は種類だけログに出す。
        public void Tick(DateTime nowUtc, WalkMapConfig config,
                WalkMapObservation? observation,
                IReadOnlyList<WalkMapRolePlace> rolePlaces) {
            lock (this.gate) {
                try {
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
                    }
                } catch (Exception ex) {
                    Console.WriteLine("walkmap: save failed: " + ex.GetType().Name);
                }
                try {
                    if (nowUtc >= this.nextSnapshotUtc) {
                        this.nextSnapshotUtc = nowUtc + SnapshotInterval;
                        this.WriteSnapshot(nowUtc, config, observation, rolePlaces);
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
                this.SaveDirtyRegions(nowUtc, config);
                this.WriteSnapshot(nowUtc, config, observation, rolePlaces);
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
                edge.Success = Math.Min(edge.Success + 1, MaxCountValue);
                edge.LastObservedUtc = nowUtc;
                region.ConsecutiveFailures.Remove(key);
                this.edgeSuccesses++;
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
            edge.Failure = Math.Min(edge.Failure + 1, MaxCountValue);
            edge.LastObservedUtc = nowUtc;
            this.edgeFailures++;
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

        // ---- 集計スナップショット ----

        void WriteSnapshot(DateTime nowUtc, WalkMapConfig config,
                WalkMapObservation? observation,
                IReadOnlyList<WalkMapRolePlace> rolePlaces) {
            var regionEntries = new List<object>();
            long totalBytes = 0;
            bool anySaveBlocked = this.saltBlocked;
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
                    var entry = this.BuildRegionEntry(nowUtc, region, label,
                        centerX, centerY, centerZ, ref cellBudget);
                    regionEntries.Add(entry);
                    totalBytes += region.FileBytes;
                    anySaveBlocked |= region.SaveBlocked;
                }
            }
            var snapshot = new {
                generatedAtUtc = nowUtc.ToString("yyyy-MM-ddTHH:mm:ssZ"),
                mode = config.Mode.ToString().ToLowerInvariant(),
                // on でも今回は記録のみ (道選びは段階3)。
                recordOnly = true,
                currentRadiusMeters = CurrentRadiusMeters,
                radiusLimitMeters = config.RadiusLimitMeters,
                expand = config.Expand,
                mapsLookup = config.MapsLookup,
                retentionDays = config.RetentionDays,
                saveBlocked = anySaveBlocked,
                regionCount = regionEntries.Count,
                capacity = new {
                    regionLimit = MaxRegions,
                    cellLimitPerRegion = MaxCellsPerRegion,
                    edgeLimitPerRegion = MaxEdgesPerRegion,
                    totalMapBytes = totalBytes,
                },
                regions = regionEntries,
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

        object BuildRegionEntry(DateTime nowUtc, RegionMap region, string label,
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
            return new {
                role = label,
                cells = region.Cells.Count,
                edges = region.Edges.Count,
                coverageRadius = possible == 0 ? 0
                    : Math.Round((double)observed / possible, 4),
                coverageReliableRadius = possible == 0 ? 0
                    : Math.Round((double)reliableInRadius / possible, 4),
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
                fileBytes = region.FileBytes,
                saveBlocked = region.SaveBlocked,
                cellListTruncated = cellList.Count < region.Cells.Count,
                cellList,
            };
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
                + " skipped " + skipped);
            this.observedCount = 0;
            this.cellCrossings = 0;
            this.edgeSuccesses = 0;
            this.edgeFailures = 0;
            this.selfRepairs = 0;
            this.jumpsDiscarded = 0;
            this.skippedReasons.Clear();
        }
    }
}
