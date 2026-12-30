using System;
using System.IO;
using System.Text.Json;

namespace SecondBot.Client {
    // ログイン・切断の回数と最終時刻を stats.json に記録する。
    // 朝夜の定期報告がジャーナルを掘らずに済むようにするための記録。
    // 記録に失敗してもBOTは止めない。壊れたJSONは CorruptJsonGuard で
    // 退避してから保存し、回数を黙ってリセットしない。退避できない
    // 間は保存を止める (issue #193 の続き)。
    // 保存先はBOTごとに持つ (issue #198)。静的フィールド1つで共有すると
    // 複数BOT同時運用で最後に作られたBOTの stats.json に全員分が混ざる。
    class ConnectionStats {
        // 同じ保存先を指すインスタンス同士 (BOT再起動時など) でも
        // 一時ファイルがぶつからないよう、書き込みは全体で直列化する。
        static readonly object Gate = new object();
        readonly string filePath;

        public ConnectionStats(string filePath) {
            this.filePath = filePath;
        }

        class Stats {
            public string SinceUtc { get; set; } = "";
            public int LoginCount { get; set; }
            public int DisconnectCount { get; set; }
            public string LastLoginUtc { get; set; } = "";
            public string LastDisconnectUtc { get; set; } = "";
        }

        public void RecordLogin() => Update(s => {
            s.LoginCount++;
            s.LastLoginUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
        });

        public void RecordDisconnect() => Update(s => {
            s.DisconnectCount++;
            s.LastDisconnectUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
        });

        void Update(Action<Stats> change) {
            lock (Gate) {
                try {
                    var (stats, canSave) = Load();
                    if (!canSave) return;
                    change(stats);
                    Directory.CreateDirectory(Path.GetDirectoryName(this.filePath)!);
                    var tmp = this.filePath + ".tmp";
                    File.WriteAllText(tmp, JsonSerializer.Serialize(stats, new JsonSerializerOptions { WriteIndented = true }));
                    File.Move(tmp, this.filePath, true);
                } catch (Exception ex) {
                    Console.WriteLine("stats record failed: " + ex.GetType().Name);
                }
            }
        }

        // 壊れたファイルは退避してから新規に始める。退避に失敗したら
        // canSave=false で保存を止め、元のファイルを上書きしない。
        // 次回の記録で読み直すので、ファイルが直されるか消えれば再開する。
        (Stats, bool) Load() {
            var fresh = new Stats { SinceUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ") };
            if (!File.Exists(this.filePath)) return (fresh, true);
            try {
                var loaded = CorruptJsonGuard.LoadWithRetry<Stats>(this.filePath,
                    s => s.SinceUtc != null && s.LastLoginUtc != null
                        && s.LastDisconnectUtc != null
                        && s.LoginCount >= 0 && s.DisconnectCount >= 0,
                    "SinceUtc");
                return (loaded, true);
            } catch (Exception e) {
                bool quarantined = CorruptJsonGuard.TryQuarantine(
                    this.filePath, "ConnectionStats", e.GetType().Name);
                return (fresh, quarantined);
            }
        }
    }
}
