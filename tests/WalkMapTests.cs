using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SecondBot.Client;

// 歩ける場所の地図 (issue #208) 段階1+2のテスト。
// 段階1: 引っかかり方向の回避・逃げ方向・近め目標。
// 段階2: shadow記録 (セル/辺/跳び除外/引っかかり失敗/自己修復)、
// ハッシュ化・権限・集計スナップショット・壊れたファイルの退避。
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

    static JsonDocument Snapshot(WalkMapRecorder recorder) =>
        JsonDocument.Parse(File.ReadAllText(recorder.SnapshotPath));

    public static void Run() {
        ConfigTests();
        AvoidanceTests();
        RecorderTests();
        RoutingTests();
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
            string[] mapFiles = Directory.GetFiles(recorder.MapDirectory, "*.json");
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
            string mapFile = Directory.GetFiles(seed.MapDirectory, "*.json")
                .Single();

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
        } finally {
            Directory.Delete(root, true);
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
            string mapFile = Directory.GetFiles(recorder.MapDirectory, "*.json")
                .Single();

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
