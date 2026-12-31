using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SecondBot.Client;

// 歩ける場所の地図 (issue #208) 段階1+2+3と日別指標のテスト。
// 段階1: 引っかかり方向の回避・逃げ方向・近め目標。
// 段階2: shadow記録 (セル/辺/跳び除外/引っかかり失敗/自己修復)、
// ハッシュ化・権限・集計スナップショット・壊れたファイルの退避。
// 段階3: 道選び (A*・目標選び・一時回避) と予測一致率。
// 日別指標: JST日付・31日保持・永続化・被覆率推移・退避。
internal static class WalkMapTests {
    static void AssertTrue(bool condition, string message) {
        if (!condition) throw new Exception(message);
    }

    static WalkMapObservation Obs(string region, double x, double y,
            bool eligible = true, string? skipReason = null,
            double? targetX = null, double? targetY = null,
            double z = 25) =>
        new WalkMapObservation(region, x, y, z, eligible, skipReason,
            targetX, targetY, 128, 128, z);

    // 地図ファイルだけ (日別指標 daily-metrics.json を除く)。
    static string[] MapFiles(string mapDirectory) =>
        Directory.GetFiles(mapDirectory, "*.json")
            .Where(f => Path.GetFileName(f).Length == 64 + 5)
            .ToArray();

    static JsonDocument Snapshot(WalkMapRecorder recorder) =>
        JsonDocument.Parse(File.ReadAllText(recorder.SnapshotPath));

    public static void Run() {
        ConfigTests();
        AvoidanceTests();
        RecorderTests();
        RoutingTests();
        DailyMetricsTests();
        CorruptAndRetentionTests();
    }

    static void ConfigTests() {
        var defaults = WalkMapConfig.FromJson("{}");
        AssertTrue(defaults.Mode == WalkMapMode.Off, "default off");
        AssertTrue(defaults.RadiusLimitMeters == 30, "radius limit default 30");
        AssertTrue(defaults.Expand, "expand default true");
        AssertTrue(!defaults.MapsLookup, "mapsLookup default false");
        AssertTrue(defaults.RetentionDays == 90, "retention default 90");
        var clamped = WalkMapConfig.FromJson(
            "{\"mode\":\"on\",\"radiusLimitMeters\":1000,\"expand\":false,"
            + "\"mapsLookup\":true,\"retentionDays\":10000}");
        AssertTrue(clamped.Mode == WalkMapMode.On, "on parsed");
        AssertTrue(clamped.RadiusLimitMeters == 60, "radius hard cap");
        AssertTrue(!clamped.Expand && clamped.MapsLookup, "booleans parsed");
        AssertTrue(clamped.RetentionDays == 365, "retention cap");
        AssertTrue(WalkMapConfig.FromJson("{\"mode\":\"yes\"}").Mode
            == WalkMapMode.Off, "unknown mode is off");
        AssertTrue(WalkMapConfig.FromJson("{\"radiusLimitMeters\":1}")
            .RadiusLimitMeters == 10, "radius floor");

        string root = Path.Combine(Path.GetTempPath(),
            "2ndbot-walkmap-config-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            string path = Path.Combine(root, "walkmap.json");
            var store = new WalkMapConfigStore(path);
            AssertTrue(store.Current.Mode == WalkMapMode.Off,
                "missing config is off");
            File.WriteAllText(path, "{\"mode\":\"shadow\"}");
            AssertTrue(store.Current.Mode == WalkMapMode.Shadow,
                "shadow loaded");
            File.WriteAllText(path, "{broken");
            AssertTrue(store.Current.Mode == WalkMapMode.Off,
                "broken config disables immediately");
        } finally {
            Directory.Delete(root, true);
        }
    }

    static void AvoidanceTests() {
        DateTime t0 = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
        AssertTrue(LoiterAvoidance.SectorName(0) == "E", "sector E");
        AssertTrue(LoiterAvoidance.SectorName(Math.PI / 2) == "N", "sector N");
        AssertTrue(LoiterAvoidance.SectorName(Math.PI) == "W", "sector W");
        AssertTrue(LoiterAvoidance.SectorName(-Math.PI / 2) == "S", "sector S");

        // 逃げは逆向き固定でなく左右も試す。
        var kinds = Enumerable.Range(0, 5)
            .Select(i => LoiterAvoidance.EscapeDirection(0, i).Kind).ToList();
        AssertTrue(kinds[0] == "reverse", "escape starts reverse");
        AssertTrue(kinds.Contains("left") && kinds.Contains("right"),
            "escape tries left and right");

        var avoidance = new LoiterAvoidance();
        avoidance.RecordStuck(0, t0); // 東へ引っかかった
        AssertTrue(avoidance.IsAvoided(0.3, t0), "stuck sector avoided");
        AssertTrue(!avoidance.IsAvoided(Math.PI, t0), "reverse not avoided");
        AssertTrue(!avoidance.IsAvoided(0, t0.AddMinutes(16)),
            "avoidance expires with the loiter session");

        var random = new Random(42);
        avoidance.RecordStuck(0, t0);
        for (int i = 0; i < 50; i++) {
            var near = avoidance.PickTarget(random, 128, 128, 128, 128,
                10, near: true, t0);
            AssertTrue(near != null, "near target picked");
            double distance = Math.Sqrt(
                Math.Pow(near!.Value.X - 128, 2)
                + Math.Pow(near.Value.Y - 128, 2));
            AssertTrue(distance >= 2.9 && distance <= 5.1,
                "near target is 3-5m: " + distance);
            double angle = Math.Atan2(near.Value.Y - 128, near.Value.X - 128);
            AssertTrue(!avoidance.IsAvoided(angle, t0),
                "near target avoids stuck direction");
            var normal = avoidance.PickTarget(random, 128, 128, 128, 128,
                10, near: false, t0);
            AssertTrue(normal != null
                && Math.Abs(normal!.Value.X - 128) <= 10
                && Math.Abs(normal.Value.Y - 128) <= 10,
                "normal target within radius");
        }
    }

    static void RecorderTests() {
        string root = Path.Combine(Path.GetTempPath(),
            "2ndbot-walkmap-tests-" + Guid.NewGuid().ToString("N"));
        string memory = Path.Combine(root, "memory");
        string log = Path.Combine(root, "log");
        Directory.CreateDirectory(memory);
        Directory.CreateDirectory(log);
        try {
            var recorder = new WalkMapRecorder(memory, log);
            var shadow = new WalkMapConfig { Mode = WalkMapMode.Shadow };
            DateTime t0 = DateTime.UtcNow.AddMinutes(-30);
            var roles = new List<WalkMapRolePlace> {
                new WalkMapRolePlace("巡回地点", "Example Region", 128, 128, 25),
            };

            // 東へ歩く: セル跨ぎで辺成功が積まれる。
            for (int i = 0; i <= 6; i++) {
                recorder.Tick(t0.AddSeconds(i * 2), shadow,
                    Obs("Example Region", 120 + i * 2, 128), roles);
            }
            // 跳び (テレポート) は辺を記録しない。
            recorder.Tick(t0.AddSeconds(16), shadow,
                Obs("Example Region", 30, 30), roles);
            recorder.Tick(t0.AddSeconds(18), shadow,
                Obs("Example Region", 32, 30), roles);
            // 座位中は記録しない。
            recorder.Tick(t0.AddSeconds(20), shadow,
                Obs("Example Region", 60, 60, eligible: false,
                    skipReason: "sitting"), roles);
            recorder.Tick(t0.AddSeconds(22), shadow,
                Obs("Example Region", 62, 60, eligible: false,
                    skipReason: "sitting"), roles);
            recorder.Flush(t0.AddSeconds(24), shadow,
                Obs("Example Region", 32, 30), roles);

            string snapshotText = File.ReadAllText(recorder.SnapshotPath);
            AssertTrue(!snapshotText.Contains("Example Region"),
                "snapshot has no region name");
            using (var snapshot = Snapshot(recorder)) {
                var rootElement = snapshot.RootElement;
                AssertTrue(rootElement.GetProperty("mode").GetString() == "shadow",
                    "snapshot mode");
                AssertTrue(rootElement.GetProperty("recordOnly").GetBoolean(),
                    "snapshot recordOnly");
                AssertTrue(rootElement.GetProperty("currentRadiusMeters")
                    .GetDouble() == 10, "current radius 10");
                var regions = rootElement.GetProperty("regions");
                AssertTrue(regions.GetArrayLength() == 1, "one region");
                var region = regions[0];
                AssertTrue(region.GetProperty("role").GetString()
                    == "現在地＝巡回地点", "role label merged");
                AssertTrue(region.GetProperty("cells").GetInt32() >= 5,
                    "cells recorded");
                AssertTrue(region.GetProperty("totalSuccess").GetInt64() >= 4,
                    "edge successes recorded");
                AssertTrue(region.GetProperty("coverageRadius").GetDouble() > 0,
                    "coverage computed");
                AssertTrue(region.GetProperty("cellList").GetArrayLength() > 0,
                    "cell list for drawing");
                string firstDate = region.GetProperty("cellList")[0]
                    .GetProperty("lastObservedDate").GetString()!;
                AssertTrue(firstDate.Length == 10,
                    "cell last observed is date only");
            }

            // 地図ファイル: ハッシュ名で、リージョン名を含まない。
            string[] mapFiles = MapFiles(recorder.MapDirectory);
            AssertTrue(mapFiles.Length == 1, "one map file");
            string fileName = Path.GetFileName(mapFiles[0]);
            AssertTrue(fileName.Length == 64 + 5
                && !fileName.Contains("Example"), "hashed file name");
            string plainHash = Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes("example region"))).ToLowerInvariant();
            AssertTrue(!fileName.StartsWith(plainHash),
                "salted hash, not plain region hash");
            AssertTrue(!File.ReadAllText(mapFiles[0]).Contains("Example"),
                "map content has no region name");
            AssertTrue(File.Exists(Path.Combine(recorder.MapDirectory, ".salt")),
                "salt file exists");
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) {
                AssertTrue(File.GetUnixFileMode(mapFiles[0])
                    == (UnixFileMode.UserRead | UnixFileMode.UserWrite),
                    "map file mode 600");
            }

            // 引っかかり: 目標までの距離が縮まない状態で辺失敗が積まれる。
            var stuckRecorder = new WalkMapRecorder(memory, log);
            DateTime s0 = t0.AddMinutes(5);
            for (int group = 0; group < 3; group++) {
                for (int i = 0; i <= 4; i++) {
                    stuckRecorder.Tick(
                        s0.AddSeconds(group * 40 + i * 2), shadow,
                        Obs("Example Region", 128, 128,
                            targetX: 140, targetY: 128), roles);
                }
            }
            stuckRecorder.Flush(s0.AddMinutes(3), shadow,
                Obs("Example Region", 128, 128), roles);
            using (var snapshot = Snapshot(stuckRecorder)) {
                var region = snapshot.RootElement.GetProperty("regions")[0];
                AssertTrue(region.GetProperty("totalFailure").GetInt64() >= 3,
                    "stuck edge failures recorded: "
                    + region.GetProperty("totalFailure").GetInt64());
                // 自己修復: 通れた辺で3回失敗したら成功回数が大きく減る
                // (東向き歩行の成功7件のうち、引っかかった辺の1件が0になる)。
                AssertTrue(region.GetProperty("totalSuccess").GetInt64() < 7,
                    "self-repair reduced success count: "
                    + region.GetProperty("totalSuccess").GetInt64());
            }

            // 別リージョンは役割名「その他」になる。
            var otherRecorder = new WalkMapRecorder(memory, log);
            DateTime o0 = t0.AddMinutes(10);
            otherRecorder.Tick(o0, shadow, Obs("Other Region", 100, 100), roles);
            otherRecorder.Tick(o0.AddSeconds(2), shadow,
                Obs("Other Region", 102, 100), roles);
            otherRecorder.Flush(o0.AddSeconds(4), shadow,
                Obs("Example Region", 128, 128), roles);
            string otherSnapshot = File.ReadAllText(otherRecorder.SnapshotPath);
            AssertTrue(!otherSnapshot.Contains("Other Region"),
                "other region name not in snapshot");
            AssertTrue(otherSnapshot.Contains("その他"),
                "other region labelled by role");

            // mode=off では記録も地図読み込みもしない。
            string offRoot = Path.Combine(root, "off");
            Directory.CreateDirectory(Path.Combine(offRoot, "memory"));
            Directory.CreateDirectory(Path.Combine(offRoot, "log"));
            var offRecorder = new WalkMapRecorder(
                Path.Combine(offRoot, "memory"), Path.Combine(offRoot, "log"));
            offRecorder.Tick(t0, new WalkMapConfig(),
                Obs("Example Region", 128, 128), roles);
            offRecorder.Flush(t0, new WalkMapConfig(),
                Obs("Example Region", 128, 128), roles);
            AssertTrue(!Directory.Exists(offRecorder.MapDirectory),
                "off creates no map directory");
            using var offSnapshot = Snapshot(offRecorder);
            AssertTrue(offSnapshot.RootElement.GetProperty("mode").GetString()
                == "off", "off snapshot mode");
            AssertTrue(offSnapshot.RootElement.GetProperty("regions")
                .GetArrayLength() == 0, "off snapshot has no regions");
            AssertTrue(offSnapshot.RootElement.GetProperty("daily")
                .GetArrayLength() == 0, "off snapshot has no daily rows");
        } finally {
            Directory.Delete(root, true);
        }
    }

    // 段階3: 道選び (A*・目標選び・一時回避) と予測一致率。
    static void RoutingTests() {
        string root = Path.Combine(Path.GetTempPath(),
            "2ndbot-walkmap-routing-" + Guid.NewGuid().ToString("N"));
        string memory = Path.Combine(root, "memory");
        string log = Path.Combine(root, "log");
        Directory.CreateDirectory(memory);
        Directory.CreateDirectory(log);
        try {
            var shadow = new WalkMapConfig { Mode = WalkMapMode.Shadow };
            var on = new WalkMapConfig { Mode = WalkMapMode.On };
            DateTime t0 = DateTime.UtcNow.AddMinutes(-30);
            var roles = new List<WalkMapRolePlace>();
            // ソルトと地図ファイルを作ってから、既知の格子で上書きする。
            var seed = new WalkMapRecorder(memory, log);
            seed.Tick(t0, shadow, Obs("Example Region", 129, 129), roles);
            seed.Tick(t0.AddSeconds(2), shadow,
                Obs("Example Region", 131, 129), roles);
            seed.Flush(t0.AddSeconds(4), shadow,
                Obs("Example Region", 131, 129), roles);
            string mapFile = MapFiles(seed.MapDirectory).Single();

            // gx,gy ともに60〜68の格子。gx64→65 は gy67,68 の
            // 隙間以外すべて失敗優勢の壁にする。
            string now = DateTime.UtcNow.ToString("o");
            var cells = new List<string>();
            var edges = new List<string>();
            for (int gx = 60; gx <= 68; gx++)
                for (int gy = 60; gy <= 68; gy++) {
                    cells.Add("{\"x\":" + gx + ",\"y\":" + gy
                        + ",\"layer\":8,\"pass\":5,\"stuck\":0,"
                        + "\"lastObservedUtc\":\"" + now
                        + "\",\"repZ\":25}");
                    foreach (var (dx, dy) in new[] {
                            (1, 0), (-1, 0), (0, 1), (0, -1) }) {
                        int tx = gx + dx, ty = gy + dy;
                        if (tx < 60 || tx > 68 || ty < 60 || ty > 68)
                            continue;
                        bool wall = gx == 64 && tx == 65 && gy <= 66;
                        edges.Add("{\"fx\":" + gx + ",\"fy\":" + gy
                            + ",\"flayer\":8,\"tx\":" + tx
                            + ",\"ty\":" + ty + ",\"tlayer\":8,"
                            + "\"success\":" + (wall ? 0 : 5)
                            + ",\"failure\":" + (wall ? 5 : 0)
                            + ",\"lastObservedUtc\":\"" + now + "\"}");
                    }
                }
            File.WriteAllText(mapFile,
                "{\"version\":1,\"decayedAtUtc\":\"" + now
                + "\",\"cells\":[" + string.Join(",", cells)
                + "],\"edges\":[" + string.Join(",", edges) + "]}");

            var recorder = new WalkMapRecorder(memory, log);
            DateTime r0 = t0.AddMinutes(5);
            // 壁を避けて隙間 (北側) を通る経路になる。
            var route = recorder.TryPlanRoute("Example Region",
                121, 129, 25, 137, 129, 25, 129, 129, 10, r0);
            AssertTrue(route != null, "route planned");
            AssertTrue(route!.HardEdges == 0,
                "route avoids failure-dominant wall: " + route.HardEdges);
            AssertTrue(route.Waypoints.Any(w => w.Y >= 133),
                "route goes through the gap");
            AssertTrue(route.Waypoints[^1].X == 137
                && route.Waypoints[^1].Y == 129,
                "last waypoint is the goal");
            AssertTrue(route.Waypoints.Count <= 12, "waypoints capped");

            // 隙間の辺を一時回避すると、同じ経路にはならない
            // (未知/失敗優勢の辺を使うか、遠回りする)。
            recorder.BlockEdgeTemporarily("Example Region",
                129, 135, 137, 135, r0);
            recorder.BlockEdgeTemporarily("Example Region",
                129, 137, 137, 137, r0);
            var rerouted = recorder.TryPlanRoute("Example Region",
                121, 129, 25, 137, 129, 25, 129, 129, 10, r0);
            AssertTrue(rerouted != null, "reroute planned");
            AssertTrue(rerouted!.HardEdges > 0 || rerouted.UnknownEdges > 0
                || rerouted.Waypoints.Count != route.Waypoints.Count,
                "blocked edge changes the route");

            // 同じセル内なら経路なし (直線移動へ倒す)。
            AssertTrue(recorder.TryPlanRoute("Example Region",
                129, 129, 25, 129.9, 129, 25, 129, 129, 10, r0) == null,
                "same cell falls back to direct");
            // 日別指標を永続化してから次のインスタンスで読む。
            recorder.Flush(r0, on, Obs("Example Region", 129, 129), roles);

            // 目標選び: 半径内・現在地から離れた既知/縁セル。
            var random = new Random(7);
            for (int i = 0; i < 30; i++) {
                var pick = recorder.TryPickTarget("Example Region", random,
                    129, 129, 25, 121, 129, 10, near: false, r0);
                AssertTrue(pick != null, "map target picked");
                double fromCenter = Math.Sqrt(
                    Math.Pow(pick!.Value.X - 129, 2)
                    + Math.Pow(pick.Value.Y - 129, 2));
                double fromCurrent = Math.Sqrt(
                    Math.Pow(pick.Value.X - 121, 2)
                    + Math.Pow(pick.Value.Y - 129, 2));
                AssertTrue(fromCenter <= 10.1 && fromCurrent >= 2.0,
                    "map target within radius: " + fromCenter);
            }
            // 地図が無いリージョンでは候補不足で null。
            AssertTrue(recorder.TryPickTarget("Unknown Region", random,
                129, 129, 25, 121, 129, 10, near: false, r0) == null,
                "no map, no map target");

            // 予測一致率: 通れると予測した辺の成功と失敗が数えられる。
            var predictor = new WalkMapRecorder(memory, log);
            DateTime p0 = t0.AddMinutes(10);
            // 隙間の行 (y=135) の成功優勢な辺で数える。
            predictor.Tick(p0, on, Obs("Example Region", 129, 135), roles);
            predictor.Tick(p0.AddSeconds(2), on,
                Obs("Example Region", 131, 135), roles);
            // 戻って、同じ辺へ向かって引っかかる。
            predictor.Tick(p0.AddSeconds(4), on,
                Obs("Example Region", 129, 135, targetX: 140, targetY: 135),
                roles);
            for (int i = 1; i <= 5; i++) {
                predictor.Tick(p0.AddSeconds(4 + i * 2), on,
                    Obs("Example Region", 129, 135,
                        targetX: 140, targetY: 135), roles);
            }
            predictor.Flush(p0.AddSeconds(20), on,
                Obs("Example Region", 129, 135), roles);
            using var snapshot = Snapshot(predictor);
            AssertTrue(!snapshot.RootElement.GetProperty("recordOnly")
                .GetBoolean(), "on is not record-only");
            var prediction = snapshot.RootElement.GetProperty("regions")[0]
                .GetProperty("prediction").GetProperty("total");
            AssertTrue(prediction.GetProperty("passableOk").GetInt32() >= 1,
                "passable prediction success counted");
            AssertTrue(prediction.GetProperty("passableFail").GetInt32() >= 1,
                "passable prediction failure counted");
            AssertTrue(prediction.GetProperty("passableRate").GetDouble()
                is >= 0 and <= 1, "passable rate in range");
            // 日別指標にも経路計画/フォールバックと予測が積まれる。
            AssertTrue(DailySum(snapshot.RootElement, "routesPlanned") >= 2,
                "daily routesPlanned counted");
            AssertTrue(DailySum(snapshot.RootElement, "routeFallbacks") >= 1,
                "daily routeFallbacks counted");
            AssertTrue(DailySum(snapshot.RootElement, "passableOk") >= 1,
                "daily prediction passableOk counted");
            AssertTrue(DailySum(snapshot.RootElement, "passableFail") >= 1,
                "daily prediction passableFail counted");
        } finally {
            Directory.Delete(root, true);
        }
    }

    static int DailySum(JsonElement snapshotRoot, string field) =>
        snapshotRoot.GetProperty("daily").EnumerateArray()
            .Sum(day => day.GetProperty(field).GetInt32());

    // 日別指標: JST境界、永続化、modeの上書き、被覆率の役割名、
    // 31日保持、壊れたファイルの退避、offでは記録しないこと。
    static void DailyMetricsTests() {
        // JST日付の境界 (UTC15時 = JST翌日0時)。
        AssertTrue(WalkMapRecorder.JstDate(
                new DateTime(2026, 12, 31, 14, 59, 0, DateTimeKind.Utc))
            == "2026-12-31", "JST date before midnight");
        AssertTrue(WalkMapRecorder.JstDate(
                new DateTime(2026, 12, 31, 15, 0, 0, DateTimeKind.Utc))
            == "2027-01-01", "JST date after midnight");

        string root = Path.Combine(Path.GetTempPath(),
            "2ndbot-walkmap-daily-" + Guid.NewGuid().ToString("N"));
        string memory = Path.Combine(root, "memory");
        string log = Path.Combine(root, "log");
        Directory.CreateDirectory(memory);
        Directory.CreateDirectory(log);
        try {
            var shadow = new WalkMapConfig { Mode = WalkMapMode.Shadow };
            var on = new WalkMapConfig { Mode = WalkMapMode.On };
            var roles = new List<WalkMapRolePlace> {
                new WalkMapRolePlace("巡回地点", "Example Region", 128, 128, 25),
            };
            // UTCでは12/31でもJSTでは1/1の出来事として数える。
            DateTime t0 = new DateTime(2026, 12, 31, 15, 30, 0,
                DateTimeKind.Utc);
            var recorder = new WalkMapRecorder(memory, log);
            // 東へ歩いて辺の成功実績を作る (後の予測一致の前提)。
            for (int i = 0; i <= 6; i++) {
                recorder.Tick(t0.AddSeconds(i * 2), shadow,
                    Obs("Example Region", 120 + i * 2, 128), roles);
            }
            recorder.RecordLoiterMove(t0, WalkMapMode.Shadow);
            recorder.RecordLoiterMove(t0, WalkMapMode.Shadow);
            recorder.RecordLoiterReached(t0, WalkMapMode.Shadow);
            recorder.RecordLoiterStuck(t0, WalkMapMode.Shadow);
            recorder.RecordRouteCompleted(t0);
            recorder.RecordRouteAbandoned(t0);
            // mode=off の出来事は数えない。
            recorder.RecordLoiterMove(t0, WalkMapMode.Off);
            recorder.RecordLoiterStuck(t0, WalkMapMode.Off);
            recorder.Flush(t0.AddSeconds(20), shadow,
                Obs("Example Region", 132, 128), roles);

            AssertTrue(File.Exists(recorder.DailyMetricsPath),
                "daily metrics file persisted");
            string dailyText = File.ReadAllText(recorder.DailyMetricsPath);
            AssertTrue(!dailyText.Contains("Example Region"),
                "daily metrics has no region name");
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) {
                AssertTrue(File.GetUnixFileMode(recorder.DailyMetricsPath)
                    == (UnixFileMode.UserRead | UnixFileMode.UserWrite),
                    "daily metrics mode 600");
            }
            using (var snapshot = Snapshot(recorder)) {
                var daily = snapshot.RootElement.GetProperty("daily");
                AssertTrue(daily.GetArrayLength() == 1, "one daily row");
                var day = daily[0];
                AssertTrue(day.GetProperty("date").GetString() == "2027-01-01",
                    "daily row is JST date");
                AssertTrue(day.GetProperty("mode").GetString() == "shadow",
                    "daily mode shadow");
                AssertTrue(day.GetProperty("loiterMoves").GetInt32() == 2,
                    "daily loiterMoves");
                AssertTrue(day.GetProperty("loiterReached").GetInt32() == 1,
                    "daily loiterReached");
                AssertTrue(day.GetProperty("stuck").GetInt32() == 1,
                    "daily stuck");
                AssertTrue(day.GetProperty("routeCompleted").GetInt32() == 1,
                    "daily routeCompleted");
                AssertTrue(day.GetProperty("routeAbandoned").GetInt32() == 1,
                    "daily routeAbandoned");
                AssertTrue(day.GetProperty("edgeSuccess").GetInt32() >= 1,
                    "daily edgeSuccess");
                // 被覆率は現在地かどうかで割れず役割名で残る。
                var coverage = day.GetProperty("coverageByRole");
                AssertTrue(coverage.TryGetProperty("巡回地点", out var patrol),
                    "coverage keyed by role name");
                double regionCoverage = snapshot.RootElement
                    .GetProperty("regions")[0]
                    .GetProperty("coverageRadius").GetDouble();
                AssertTrue(Math.Abs(patrol.GetProperty("coverageRadius")
                        .GetDouble() - regionCoverage) < 0.0001,
                    "daily coverage matches snapshot coverage");
                AssertTrue(patrol.TryGetProperty(
                        "coverageReliableRadius", out _),
                    "daily reliable coverage present");
            }

            // 再起動相当: 別インスタンスでも読み戻せ、同日に
            // mode=on へ切り替えたら mode は最後の値になる。
            var restarted = new WalkMapRecorder(memory, log);
            restarted.Flush(t0.AddMinutes(1), on,
                Obs("Example Region", 124, 128), roles);
            using (var snapshot = Snapshot(restarted)) {
                var day = snapshot.RootElement.GetProperty("daily")[0];
                AssertTrue(day.GetProperty("mode").GetString() == "on",
                    "daily mode is last mode of the day");
                AssertTrue(day.GetProperty("loiterMoves").GetInt32() == 2,
                    "daily counts survive restart");
            }

            // mode=off でも過去分は表示するが、新しい行は作らない。
            var offRecorder = new WalkMapRecorder(memory, log);
            offRecorder.Flush(t0.AddDays(1), new WalkMapConfig(),
                Obs("Example Region", 124, 128), roles);
            using (var snapshot = Snapshot(offRecorder)) {
                var daily = snapshot.RootElement.GetProperty("daily");
                AssertTrue(daily.GetArrayLength() == 1,
                    "off shows history without adding a row");
                AssertTrue(snapshot.RootElement.GetProperty("mode")
                    .GetString() == "off", "off snapshot mode with daily");
            }

            // 辺失敗と予測一致も日別に積まれる。東向きに通れた辺へ
            // 向かって引っかかると passableFail になる。
            var edgeRecorder = new WalkMapRecorder(memory, log);
            DateTime e0 = t0.AddMinutes(5);
            for (int i = 0; i <= 4; i++) {
                edgeRecorder.Tick(e0.AddSeconds(i * 2), shadow,
                    Obs("Example Region", 128, 128,
                        targetX: 140, targetY: 128), roles);
            }
            edgeRecorder.Flush(e0.AddMinutes(1), shadow,
                Obs("Example Region", 128, 128), roles);
            using (var snapshot = Snapshot(edgeRecorder)) {
                AssertTrue(DailySum(snapshot.RootElement, "edgeFailure") >= 1,
                    "daily edgeFailure counted");
                AssertTrue(DailySum(snapshot.RootElement, "passableFail") >= 1,
                    "daily passableFail counted");
            }

            // 複数BOT分離: 別フォルダの指標は混ざらない。
            string otherRoot = Path.Combine(root, "other");
            Directory.CreateDirectory(Path.Combine(otherRoot, "memory"));
            Directory.CreateDirectory(Path.Combine(otherRoot, "log"));
            var other = new WalkMapRecorder(
                Path.Combine(otherRoot, "memory"),
                Path.Combine(otherRoot, "log"));
            other.RecordLoiterStuck(t0, WalkMapMode.Shadow);
            other.RecordLoiterStuck(t0, WalkMapMode.Shadow);
            other.Flush(t0, shadow, Obs("Example Region", 128, 128), roles);
            using (var snapshot = Snapshot(other)) {
                AssertTrue(DailySum(snapshot.RootElement, "stuck") == 2,
                    "other bot daily metrics are separate");
            }
        } finally {
            Directory.Delete(root, true);
        }

        // 31日保持: 当日と30日前は残り、31日前以前は捨てる。
        string keepRoot = Path.Combine(Path.GetTempPath(),
            "2ndbot-walkmap-daily-keep-" + Guid.NewGuid().ToString("N"));
        string keepMemory = Path.Combine(keepRoot, "memory");
        string keepLog = Path.Combine(keepRoot, "log");
        Directory.CreateDirectory(Path.Combine(keepMemory, "walkmap"));
        Directory.CreateDirectory(keepLog);
        try {
            DateTime now = DateTime.UtcNow;
            string Row(int daysAgo, int stuck) =>
                "{\"date\":\"" + WalkMapRecorder.JstDate(
                    now.AddDays(-daysAgo))
                + "\",\"mode\":\"shadow\",\"stuck\":" + stuck
                + ",\"loiterMoves\":0,\"loiterReached\":0"
                + ",\"routesPlanned\":0,\"routeFallbacks\":0"
                + ",\"routeAbandoned\":0,\"routeCompleted\":0"
                + ",\"edgeSuccess\":0,\"edgeFailure\":0"
                + ",\"passableOk\":0,\"passableFail\":0"
                + ",\"hardOk\":0,\"hardFail\":0"
                + ",\"coverageByRole\":{}}";
            File.WriteAllText(
                Path.Combine(keepMemory, "walkmap", "daily-metrics.json"),
                "{\"version\":1,\"daily\":["
                + Row(40, 40) + "," + Row(31, 31) + ","
                + Row(30, 30) + "," + Row(0, 7) + "]}");
            var keeper = new WalkMapRecorder(keepMemory, keepLog);
            keeper.Flush(now, new WalkMapConfig { Mode = WalkMapMode.Shadow },
                Obs("Example Region", 128, 128), new List<WalkMapRolePlace>());
            using var snapshot = Snapshot(keeper);
            var daily = snapshot.RootElement.GetProperty("daily");
            AssertTrue(daily.GetArrayLength() == 2,
                "daily retention keeps 31 days: " + daily.GetArrayLength());
            AssertTrue(DailySum(snapshot.RootElement, "stuck") == 37,
                "daily retention drops older rows");
            AssertTrue(!File.ReadAllText(keeper.DailyMetricsPath)
                    .Contains(WalkMapRecorder.JstDate(now.AddDays(-40))),
                "pruned daily row removed from file");
        } finally {
            Directory.Delete(keepRoot, true);
        }

        // 壊れた日別指標は退避して空から再開し、稼働は止めない。
        string corruptRoot = Path.Combine(Path.GetTempPath(),
            "2ndbot-walkmap-daily-corrupt-" + Guid.NewGuid().ToString("N"));
        string corruptMemory = Path.Combine(corruptRoot, "memory");
        string corruptLog = Path.Combine(corruptRoot, "log");
        Directory.CreateDirectory(Path.Combine(corruptMemory, "walkmap"));
        Directory.CreateDirectory(corruptLog);
        try {
            var shadow = new WalkMapConfig { Mode = WalkMapMode.Shadow };
            DateTime now = DateTime.UtcNow;
            string dailyPath = Path.Combine(
                corruptMemory, "walkmap", "daily-metrics.json");
            File.WriteAllText(dailyPath, "{broken json");
            var recovered = new WalkMapRecorder(corruptMemory, corruptLog);
            recovered.RecordLoiterMove(now, WalkMapMode.Shadow);
            recovered.Flush(now, shadow, Obs("Example Region", 128, 128),
                new List<WalkMapRolePlace>());
            AssertTrue(Directory.GetFiles(
                    Path.Combine(corruptMemory, "walkmap"), "*.corrupt-*")
                .Length >= 1, "corrupt daily metrics quarantined");
            AssertTrue(File.Exists(dailyPath),
                "daily metrics recreated after quarantine");
            using (var snapshot = Snapshot(recovered)) {
                AssertTrue(DailySum(snapshot.RootElement, "loiterMoves") == 1,
                    "daily metrics resume after quarantine");
                AssertTrue(!snapshot.RootElement
                        .GetProperty("dailyMetricsSaveBlocked").GetBoolean(),
                    "daily saving resumed after quarantine");
            }

            // シンボリックリンク先は読み書きせず、保存停止を出す。
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) {
                string target = Path.Combine(corruptRoot, "target.txt");
                File.WriteAllText(target, "keep me");
                File.Delete(dailyPath);
                File.CreateSymbolicLink(dailyPath, target);
                var linked = new WalkMapRecorder(corruptMemory, corruptLog);
                linked.RecordLoiterMove(now, WalkMapMode.Shadow);
                linked.Flush(now, shadow, Obs("Example Region", 128, 128),
                    new List<WalkMapRolePlace>());
                AssertTrue(File.ReadAllText(target) == "keep me",
                    "daily symlink target untouched");
                using var snapshot = Snapshot(linked);
                AssertTrue(snapshot.RootElement
                        .GetProperty("dailyMetricsSaveBlocked").GetBoolean(),
                    "daily symlink reported save-blocked");
                AssertTrue(snapshot.RootElement.GetProperty("saveBlocked")
                        .GetBoolean(),
                    "daily save-blocked included in saveBlocked");
                // 保存停止中もメモリ上の指標は集計に出る。
                AssertTrue(DailySum(snapshot.RootElement, "loiterMoves") == 1,
                    "daily metrics shown while save-blocked");
            }
        } finally {
            Directory.Delete(corruptRoot, true);
        }
    }

    static void CorruptAndRetentionTests() {
        string root = Path.Combine(Path.GetTempPath(),
            "2ndbot-walkmap-corrupt-" + Guid.NewGuid().ToString("N"));
        string memory = Path.Combine(root, "memory");
        string log = Path.Combine(root, "log");
        Directory.CreateDirectory(memory);
        Directory.CreateDirectory(log);
        try {
            var shadow = new WalkMapConfig { Mode = WalkMapMode.Shadow };
            DateTime t0 = DateTime.UtcNow.AddMinutes(-10);
            var roles = new List<WalkMapRolePlace>();
            var recorder = new WalkMapRecorder(memory, log);
            recorder.Tick(t0, shadow, Obs("Example Region", 128, 128), roles);
            recorder.Tick(t0.AddSeconds(2), shadow,
                Obs("Example Region", 130, 128), roles);
            recorder.Flush(t0.AddSeconds(4), shadow,
                Obs("Example Region", 130, 128), roles);
            string mapFile = MapFiles(recorder.MapDirectory).Single();

            // 壊れた地図は退避され、空から再開する (黙って上書きしない)。
            File.WriteAllText(mapFile, "{broken json");
            var recovered = new WalkMapRecorder(memory, log);
            recovered.Tick(t0.AddMinutes(1), shadow,
                Obs("Example Region", 128, 128), roles);
            recovered.Tick(t0.AddMinutes(1).AddSeconds(2), shadow,
                Obs("Example Region", 130, 128), roles);
            recovered.Flush(t0.AddMinutes(1).AddSeconds(4), shadow,
                Obs("Example Region", 130, 128), roles);
            AssertTrue(Directory.GetFiles(recorder.MapDirectory, "*.corrupt-*")
                .Length >= 1, "corrupt map quarantined");
            AssertTrue(File.Exists(mapFile), "map recreated after quarantine");

            // 範囲外の値を含む地図は、異常なセルだけ捨てて読む。
            string oldDate = DateTime.UtcNow.AddDays(-200).ToString("o");
            string crafted = "{\"version\":1,\"decayedAtUtc\":\""
                + DateTime.UtcNow.ToString("o") + "\",\"cells\":["
                + "{\"x\":999,\"y\":1,\"layer\":8,\"pass\":5,\"stuck\":0,"
                + "\"lastObservedUtc\":\"" + DateTime.UtcNow.ToString("o")
                + "\",\"repZ\":25},"
                + "{\"x\":10,\"y\":10,\"layer\":8,\"pass\":5,\"stuck\":0,"
                + "\"lastObservedUtc\":\"" + oldDate + "\",\"repZ\":25}"
                + "],\"edges\":[]}";
            File.WriteAllText(mapFile, crafted);
            var pruned = new WalkMapRecorder(memory, log);
            pruned.Tick(t0.AddMinutes(2), shadow,
                Obs("Example Region", 128, 128), roles);
            pruned.Tick(t0.AddMinutes(2).AddSeconds(2), shadow,
                Obs("Example Region", 130, 128), roles);
            // retentionDays=90 より古いセルは保存時に捨てられる。
            pruned.Flush(t0.AddMinutes(2).AddSeconds(4), shadow,
                Obs("Example Region", 130, 128), roles);
            string saved = File.ReadAllText(mapFile);
            AssertTrue(!saved.Contains("\"x\":999"), "out-of-range cell dropped");
            AssertTrue(!saved.Contains("\"x\":10,\"y\":10"),
                "retention-expired cell dropped");

            // シンボリックリンク先は読み書きしない。
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) {
                string target = Path.Combine(root, "target.txt");
                File.WriteAllText(target, "keep me");
                File.Delete(mapFile);
                File.CreateSymbolicLink(mapFile, target);
                var linked = new WalkMapRecorder(memory, log);
                linked.Tick(t0.AddMinutes(3), shadow,
                    Obs("Example Region", 128, 128), roles);
                linked.Tick(t0.AddMinutes(3).AddSeconds(2), shadow,
                    Obs("Example Region", 130, 128), roles);
                linked.Flush(t0.AddMinutes(3).AddSeconds(4), shadow,
                    Obs("Example Region", 130, 128), roles);
                AssertTrue(File.ReadAllText(target) == "keep me",
                    "symlink target untouched");
                using var snapshot = Snapshot(linked);
                AssertTrue(snapshot.RootElement.GetProperty("saveBlocked")
                    .GetBoolean(), "symlink map reported save-blocked");
            }
        } finally {
            Directory.Delete(root, true);
        }
    }
}
