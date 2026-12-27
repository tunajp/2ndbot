using System.Text.Json;
using LibreMetaverse;

namespace SecondBot.Client {
    // gestures.json: キーワードに反応するジェスチャー、ランダムジェスチャー、
    // 褒められたときのジェスチャー。
    // { "Reactions": [ { "Keyword": "もさもさ❤", "Gesture": "uuid" } ],
    //   "Random": [ "uuid", ... ],
    //   "PraiseGesture": "uuid" }
    // PraiseGesture は任意。未設定・ゼロUUID・不正値なら褒めリアクションは
    // 組み込みアニメーション (JUMP_FOR_JOY) にフォールバックする。
    // ジェスチャー自体がチャットを出す場合があるため、指定するジェスチャーの
    // 中身 (発言が入っていないか) は設定する人が確認すること。
    public class Gestures {
        private readonly string path;
        private DateTime loadedAt = DateTime.MinValue;
        private List<(string Keyword, UUID Gesture)> reactions = new();
        private List<UUID> random = new();
        private UUID? praiseGesture;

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
                this.praiseGesture = ParsePraiseGesture(root);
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

        // PraiseGesture の読み取り。未設定・ゼロUUID・不正値・文字列以外は
        // null (フォールバック) に倒す。UUIDそのものはログに出さない。
        internal static UUID? ParsePraiseGesture(JsonElement root) {
            if (!root.TryGetProperty("PraiseGesture", out var value)) return null;
            if (value.ValueKind != JsonValueKind.String) return null;
            string text = value.GetString() ?? "";
            if (!UUID.TryParse(text, out var uuid)) return null;
            return uuid == UUID.Zero ? null : uuid;
        }

        // 褒めリアクション用のジェスチャーが設定されていれば再生して true。
        // 未設定・再生失敗なら false を返し、呼び出し側が組み込み
        // アニメーションへフォールバックする。再生が長引く場合は
        // 始まっているものとみなして待たない。
        public async Task<bool> TryPlayPraiseAsync(GridClient client) {
            this.ReloadIfChanged();
            if (this.praiseGesture == null) return false;
            try {
                Task play = client.Self.PlayGestureAsync(this.praiseGesture.Value);
                Task finished = await Task.WhenAny(play, Task.Delay(3000));
                if (finished == play && play.IsFaulted) {
                    Console.WriteLine("praise gesture failed: "
                        + (play.Exception?.InnerException?.Message ?? "unknown"));
                    return false;
                }
                return true;
            } catch (Exception e) {
                Console.WriteLine("praise gesture failed: " + e.Message);
                return false;
            }
        }

        public void PlayRandom(GridClient client, int num) {
            this.ReloadIfChanged();
            if (this.random.Count == 0) return;
            _ = client.Self.PlayGestureAsync(this.random[Math.Abs(num) % this.random.Count]);
        }
    }
}
