using System.Text.Json;
using LibreMetaverse;

namespace SecondBot.Client {
    // gestures.json: キーワードに反応するジェスチャーと、ランダムジェスチャー。
    // { "Reactions": [ { "Keyword": "もさもさ❤", "Gesture": "uuid" } ],
    //   "Random": [ "uuid", ... ] }
    public class Gestures {
        private readonly string path;
        private DateTime loadedAt = DateTime.MinValue;
        private List<(string Keyword, UUID Gesture)> reactions = new();
        private List<UUID> random = new();

        public Gestures(string path) { this.path = path; }

        private void ReloadIfChanged() {
            try {
                if (!File.Exists(this.path)) return;
                var mtime = File.GetLastWriteTimeUtc(this.path);
                if (mtime <= this.loadedAt) return;
                using var doc = JsonDocument.Parse(File.ReadAllText(this.path));
                var root = doc.RootElement;
                var newReactions = new List<(string, UUID)>();
                if (root.TryGetProperty("Reactions", out var rs)) {
                    foreach (var r in rs.EnumerateArray()) {
                        string kw = r.GetProperty("Keyword").GetString() ?? "";
                        string g = r.GetProperty("Gesture").GetString() ?? "";
                        if (kw.Length > 0 && UUID.TryParse(g, out var uuid)) newReactions.Add((kw, uuid));
                    }
                }
                var newRandom = new List<UUID>();
                if (root.TryGetProperty("Random", out var rnd)) {
                    foreach (var r in rnd.EnumerateArray()) {
                        if (UUID.TryParse(r.GetString() ?? "", out var uuid)) newRandom.Add(uuid);
                    }
                }
                this.reactions = newReactions;
                this.random = newRandom;
                this.loadedAt = mtime;
            } catch (Exception e) {
                Console.WriteLine("gestures.json: " + e.Message);
            }
        }

        // キーワードに当たったらジェスチャーを出して true（以降のコマンド処理は止める）。
        public bool TryReact(GridClient client, string message) {
            this.ReloadIfChanged();
            foreach (var (keyword, gesture) in this.reactions) {
                if (message.Contains(keyword)) {
                    Thread.Sleep(1000);
                    _ = client.Self.PlayGestureAsync(gesture);
                    return true;
                }
            }
            return false;
        }

        public void PlayRandom(GridClient client, int num) {
            this.ReloadIfChanged();
            if (this.random.Count == 0) return;
            _ = client.Self.PlayGestureAsync(this.random[Math.Abs(num) % this.random.Count]);
        }
    }
}
