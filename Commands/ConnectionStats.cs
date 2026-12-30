using System;
using System.IO;
using System.Text.Json;

namespace SecondBot.Client {
    // ログイン・切断の回数と最終時刻を stats.json に記録する。
    // 朝夜の定期報告がジャーナルを掘らずに済むようにするための記録。
    // 記録に失敗してもBOTは止めない。壊れたJSONは CorruptJsonGuard で
    // 退避してから保存し、回数を黙ってリセットしない。退避できない
    // 間は保存を止める (issue #193 の続き)。
    static class ConnectionStats {
        static readonly object Gate = new object();

        class Stats {
            public string SinceUtc { get; set; } = "";
            public int LoginCount { get; set; }
            public int DisconnectCount { get; set; }
            public string LastLoginUtc { get; set; } = "";
            public string LastDisconnectUtc { get; set; } = "";
        }

        public static string? StatsPath;
        static string FilePath => StatsPath ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "log", "stats.json");

        public static void RecordLogin() => Update(s => {
            s.LoginCount++;
            s.LastLoginUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
        });

        public static void RecordDisconnect() => Update(s => {
            s.DisconnectCount++;
            s.LastDisconnectUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
        });

        static void Update(Action<Stats> change) {
            lock (Gate) {
                try {
                    var (stats, canSave) = Load();
                    if (!canSave) return;
                    change(stats);
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                    var tmp = FilePath + ".tmp";
                    File.WriteAllText(tmp, JsonSerializer.Serialize(stats, new JsonSerializerOptions { WriteIndented = true }));
                    File.Move(tmp, FilePath, true);
                } catch (Exception ex) {
                    Console.WriteLine("stats record failed: " + ex.GetType().Name);
                }
            }
        }

        // 壊れたファイルは退避してから新規に始める。退避に失敗したら
        // canSave=false で保存を止め、元のファイルを上書きしない。
        // 次回の記録で読み直すので、ファイルが直されるか消えれば再開する。
        static (Stats, bool) Load() {
            var fresh = new Stats { SinceUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") };
            if (!File.Exists(FilePath)) return (fresh, true);
            try {
                var loaded = CorruptJsonGuard.LoadWithRetry<Stats>(FilePath,
                    s => s.SinceUtc != null && s.LastLoginUtc != null
                        && s.LastDisconnectUtc != null
                        && s.LoginCount >= 0 && s.DisconnectCount >= 0,
                    "SinceUtc");
                return (loaded, true);
            } catch (Exception e) {
                bool quarantined = CorruptJsonGuard.TryQuarantine(
                    FilePath, "ConnectionStats", e.GetType().Name);
                return (fresh, quarantined);
            }
        }
    }
}
