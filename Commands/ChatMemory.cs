using LibreMetaverse;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SecondBot.Client {

    // 相手ごとの会話の記憶。再起動しても消えないよう memory/<UUID>.json に保存する。
    // 直近の会話が増えたら、古い分は要約 (Summary) に畳み込んでから捨てる。
    public class ChatMemoryTurn {
        public string User { get; set; } = "";
        public string Assistant { get; set; } = "";
        public string Time { get; set; } = "";
    }

    public class ChatMemoryData {
        public string Uuid { get; set; } = "";
        public string Name { get; set; } = "";
        public string Summary { get; set; } = "";
        public List<ChatMemoryTurn> Turns { get; set; } = new List<ChatMemoryTurn>();
        public string Updated { get; set; } = "";
        // 取扱説明書の案内を済ませたバージョン (同じ案内を繰り返さないため)
        public int ManualVersionOffered { get; set; } = 0;
    }

    public class ChatMemoryStore {
        // この往復数を超えたら要約する
        public const int MaxTurnsBeforeCompaction = 24;
        // 要約後もそのまま残す直近の往復数
        public const int KeepTurnsAfterCompaction = 10;

        private readonly string directory;
        private readonly object lockObject = new object();
        private readonly Dictionary<UUID, ChatMemoryData> cache = new Dictionary<UUID, ChatMemoryData>();
        private readonly HashSet<UUID> compacting = new HashSet<UUID>();

        public ChatMemoryStore() : this(Path.Combine(AppContext.BaseDirectory, "memory")) {
        }

        public ChatMemoryStore(string directory) {
            this.directory = directory;
        }

        private string FilePath(UUID uuid) {
            return Path.Combine(this.directory, uuid.ToString() + ".json");
        }

        // 呼び出し側で lockObject を保持していること
        private ChatMemoryData LoadLocked(UUID uuid) {
            if (this.cache.TryGetValue(uuid, out var cached)) {
                return cached;
            }
            var data = new ChatMemoryData() { Uuid = uuid.ToString() };
            string path = this.FilePath(uuid);
            try {
                if (File.Exists(path)) {
                    string json = File.ReadAllText(path);
                    var loaded = JsonSerializer.Deserialize<ChatMemoryData>(json);
                    if (loaded != null) {
                        data = loaded;
                        data.Uuid = uuid.ToString();
                        if (data.Turns == null) data.Turns = new List<ChatMemoryTurn>();
                        if (data.Summary == null) data.Summary = "";
                    }
                }
            } catch (Exception e) {
                // 壊れたファイルで会話自体を止めない。空の記憶から始める。
                Console.WriteLine("ChatMemory load error: " + e.Message);
            }
            this.cache[uuid] = data;
            return data;
        }

        // 呼び出し側で lockObject を保持していること
        private void SaveLocked(ChatMemoryData data) {
            try {
                Directory.CreateDirectory(this.directory);
                data.Updated = DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss");
                string json = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
                string path = this.FilePath(new UUID(data.Uuid));
                string tmpPath = path + ".tmp";
                File.WriteAllText(tmpPath, json);
                File.Move(tmpPath, path, true);
            } catch (Exception e) {
                Console.WriteLine("ChatMemory save error: " + e.Message);
            }
        }

        public string GetSummary(UUID uuid) {
            lock (this.lockObject) {
                return this.LoadLocked(uuid).Summary;
            }
        }

        public List<ChatMemoryTurn> GetTurns(UUID uuid) {
            lock (this.lockObject) {
                // プロンプト組み立て中に書き換わらないようコピーを返す
                return new List<ChatMemoryTurn>(this.LoadLocked(uuid).Turns);
            }
        }

        // 会話を1往復追加して保存する。要約が必要になったら true。
        public bool AddTurn(UUID uuid, string name, string userMessage, string assistantMessage) {
            lock (this.lockObject) {
                var data = this.LoadLocked(uuid);
                if (name != null && name.Length > 0) data.Name = name;
                data.Turns.Add(new ChatMemoryTurn() {
                    User = userMessage,
                    Assistant = assistantMessage,
                    Time = DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss")
                });
                this.SaveLocked(data);
                return data.Turns.Count > MaxTurnsBeforeCompaction;
            }
        }

        public int GetManualVersionOffered(UUID uuid) {
            lock (this.lockObject) {
                return this.LoadLocked(uuid).ManualVersionOffered;
            }
        }

        public void SetManualVersionOffered(UUID uuid, int version) {
            lock (this.lockObject) {
                var data = this.LoadLocked(uuid);
                if (data.ManualVersionOffered >= version) return;
                data.ManualVersionOffered = version;
                this.SaveLocked(data);
            }
        }

        public void Clear(UUID uuid) {
            lock (this.lockObject) {
                this.cache.Remove(uuid);
                this.compacting.Remove(uuid);
                try {
                    string path = this.FilePath(uuid);
                    if (File.Exists(path)) File.Delete(path);
                } catch (Exception e) {
                    Console.WriteLine("ChatMemory delete error: " + e.Message);
                }
            }
        }

        // 要約の材料を取り出す。すでに要約中・要約不要なら null。
        // 戻り値は (これまでの要約, 畳み込む古い会話, 畳み込む往復数)
        public (string, List<ChatMemoryTurn>, int)? BeginCompaction(UUID uuid) {
            lock (this.lockObject) {
                if (this.compacting.Contains(uuid)) return null;
                var data = this.LoadLocked(uuid);
                if (data.Turns.Count <= MaxTurnsBeforeCompaction) return null;
                int foldCount = data.Turns.Count - KeepTurnsAfterCompaction;
                var foldTurns = data.Turns.Take(foldCount).ToList();
                this.compacting.Add(uuid);
                return (data.Summary, foldTurns, foldCount);
            }
        }

        // 要約結果を反映する。要約中に増えた会話は消さない。
        public void CompleteCompaction(UUID uuid, int foldCount, string newSummary) {
            lock (this.lockObject) {
                this.compacting.Remove(uuid);
                var data = this.LoadLocked(uuid);
                if (newSummary == null || newSummary.Trim().Length == 0) return;
                int removeCount = Math.Min(foldCount, data.Turns.Count);
                data.Turns.RemoveRange(0, removeCount);
                data.Summary = newSummary.Trim();
                this.SaveLocked(data);
                Console.WriteLine("ChatMemory compacted: " + uuid + " summary=" + data.Summary.Length + "chars turns=" + data.Turns.Count);
            }
        }

        public void CancelCompaction(UUID uuid) {
            lock (this.lockObject) {
                this.compacting.Remove(uuid);
            }
        }
    }
}
