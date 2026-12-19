using System;
using System.IO;
using System.Text.Json;

namespace SecondBot.Client {
    // ログイン・切断の回数と最終時刻を stats.json に記録する。
    // 朝夜の定期報告がジャーナルを掘らずに済むようにするための記録。
    // 記録に失敗してもBOTは止めない。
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
                    var stats = Load();
                    change(stats);
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                    var tmp = FilePath + ".tmp";
                    File.WriteAllText(tmp, JsonSerializer.Serialize(stats, new JsonSerializerOptions { WriteIndented = true }));
                    File.Move(tmp, FilePath, true);
                } catch (Exception ex) {
                    Console.WriteLine("stats record failed: " + ex.Message);
                }
            }
        }

        static Stats Load() {
            try {
                if (File.Exists(FilePath)) {
                    var s = JsonSerializer.Deserialize<Stats>(File.ReadAllText(FilePath));
                    if (s != null) return s;
                }
            } catch { }
            return new Stats { SinceUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") };
        }
    }
}
