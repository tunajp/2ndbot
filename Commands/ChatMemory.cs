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
        // 久しぶりの迎え待ち (issue #159)。迎えが出るまで最大3回の
        // 送信済み返答・24時間だけ持ち越す。記憶削除と一緒に消える。
        public LongTimeNoSeePending? PendingLongTimeNoSee { get; set; } = null;
    }

    public class ChatMemoryStore {
        // この往復数を超えたら要約する
        public const int MaxTurnsBeforeCompaction = 24;
        // 要約後もそのまま残す直近の往復数
        public const int KeepTurnsAfterCompaction = 10;
        // 壊れた記憶ファイルの退避を残す世代数 (issue #182)。
        // 復旧の手がかりとして残すが、個人の記憶を含むファイルを
        // 無制限に溜めないよう古いものから消す。
        public const int MaxCorruptGenerations = 3;

        private readonly string directory;
        private readonly object lockObject = new object();
        private readonly Dictionary<UUID, ChatMemoryData> cache = new Dictionary<UUID, ChatMemoryData>();
        private readonly HashSet<UUID> compacting = new HashSet<UUID>();
        // 迎え指示を渡した返答が生成中の相手。並行返答で同じ迎えを
        // 二重に指示しないための一時的な確保で、保存はしない。
        private readonly HashSet<UUID> longTimeNoSeeInFlight = new HashSet<UUID>();
        // 壊れた記憶ファイルの退避に失敗した相手。元ファイルを
        // 上書きで消さないよう、再起動まで保存を止める (issue #182)。
        private readonly HashSet<UUID> saveBlocked = new HashSet<UUID>();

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
            if (File.Exists(path)) {
                try {
                    // 外部編集の保存途中を壊れたと誤判定しないよう
                    // 短い間隔で数回試す (issue #195)
                    var loaded = CorruptJsonGuard.LoadWithRetry<ChatMemoryData>(
                        path, data => true);
                    data = loaded;
                    data.Uuid = uuid.ToString();
                    data.Turns = (data.Turns ?? new List<ChatMemoryTurn>())
                        .Where(turn => turn != null).ToList();
                    if (data.Summary == null) data.Summary = "";
                    if (data.PendingLongTimeNoSee != null) {
                        data.PendingLongTimeNoSee.Kind ??= "";
                        data.PendingLongTimeNoSee.Bucket ??= "";
                        data.PendingLongTimeNoSee.DetectedAt ??= "";
                    }
                } catch (Exception e) {
                    // 壊れたファイルで会話自体を止めない。ただし次の保存で
                    // 上書きして復旧の手がかりを消さないよう、元ファイルを
                    // 退避してから空の記憶で始める (issue #182)。
                    // ログには中身・パス・相手の識別子を出さず例外の種類だけ残す。
                    try {
                        this.QuarantineCorruptFile(uuid, path);
                        Console.WriteLine("ChatMemory load error: quarantined corrupt file reason="
                            + e.GetType().Name);
                    } catch (Exception quarantineError) {
                        this.saveBlocked.Add(uuid);
                        Console.WriteLine("ChatMemory load error: quarantine failed reason="
                            + quarantineError.GetType().Name
                            + " (saving disabled for this partner until restart)");
                    }
                }
            }
            this.cache[uuid] = data;
            return data;
        }

        // 壊れた記憶ファイルを日時付きの名前へ移動し、世代上限を
        // 超えた古い退避を消す。呼び出し側で lockObject を保持していること。
        private void QuarantineCorruptFile(UUID uuid, string path) {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string quarantinePath = path + ".corrupt-" + stamp;
            for (int suffix = 2; File.Exists(quarantinePath); suffix++)
                quarantinePath = path + ".corrupt-" + stamp + "-" + suffix;
            File.Move(path, quarantinePath);
            string pattern = uuid.ToString() + ".json.corrupt-*";
            var generations = Directory.GetFiles(this.directory, pattern)
                .OrderByDescending(file => file, StringComparer.Ordinal)
                .ToList();
            foreach (string old in generations.Skip(MaxCorruptGenerations)) {
                try {
                    File.Delete(old);
                } catch (Exception e) {
                    Console.WriteLine("ChatMemory corrupt cleanup error: "
                        + e.GetType().Name);
                }
            }
        }

        // 呼び出し側で lockObject を保持していること
        private void SaveLocked(ChatMemoryData data) {
            // 退避に失敗した相手は元ファイルを上書きしない (issue #182)。
            if (UUID.TryParse(data.Uuid, out var uuid) && this.saveBlocked.Contains(uuid))
                return;
            try {
                Directory.CreateDirectory(this.directory);
                data.Updated = DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss");
                string json = JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true });
                string path = this.FilePath(new UUID(data.Uuid));
                string tmpPath = path + ".tmp";
                File.WriteAllText(tmpPath, json);
                if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                    File.SetUnixFileMode(tmpPath,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite);
                File.Move(tmpPath, path, true);
            } catch (Exception e) {
                Console.WriteLine("ChatMemory save error: " + e.GetType().Name);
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
                return this.LoadLocked(uuid).Turns.Select(turn => new ChatMemoryTurn {
                    User = IntentCatalog.NeutralizeTags(turn.User ?? ""),
                    Assistant = IntentCatalog.NeutralizeTags(turn.Assistant ?? ""),
                    Time = turn.Time
                }).ToList();
            }
        }

        // 会話を1往復追加して保存する。要約が必要になったら true。
        public bool AddTurn(UUID uuid, string name, string userMessage, string assistantMessage) {
            lock (this.lockObject) {
                var data = this.LoadLocked(uuid);
                if (name != null && name.Length > 0) data.Name = name;
                data.Turns.Add(new ChatMemoryTurn() {
                    User = IntentCatalog.NeutralizeTags(userMessage),
                    Assistant = IntentCatalog.NeutralizeTags(assistantMessage),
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

        // 久しぶりの迎え待ちを確保する (issue #159)。
        // 既存の持ち越しがあればそれを使い、無ければ今回の検知
        // (detectedKind/detectedBucket) から作る。期限切れ・壊れた
        // 状態は消してから判定し直す。履歴なし迎えは、今も挨拶対象
        // (仲いい人リストかSLフレンドリスト) にいる場合だけ続ける。
        // eligible は挨拶専用で、仲いい人判定や権限には使わない。
        // SLフレンドリスト未準備で対象か確定できない間も true を
        // 渡し、既存の迎え待ちを誤って取り消さない。
        // 確保できた返答だけが迎え指示を受け取り、並行返答では
        // Claimed=false で指示を渡さない。
        public LongTimeNoSeeClaim ClaimLongTimeNoSee(UUID uuid,
                string? detectedKind, string? detectedBucket, bool eligible, DateTime now) {
            lock (this.lockObject) {
                var result = new LongTimeNoSeeClaim();
                var data = this.LoadLocked(uuid);
                var existing = data.PendingLongTimeNoSee;
                bool dirty = false;
                if (existing != null && LongTimeNoSee.IsExpired(existing, now)) {
                    result.Expired = existing.Clone();
                    data.PendingLongTimeNoSee = null;
                    existing = null;
                    dirty = true;
                } else if (existing != null
                        && existing.Kind == "friend-no-history" && !eligible) {
                    result.Cancelled = existing.Clone();
                    data.PendingLongTimeNoSee = null;
                    existing = null;
                    dirty = true;
                }
                if (existing == null && detectedKind != null && detectedBucket != null
                        && (detectedKind != "friend-no-history" || eligible)) {
                    existing = LongTimeNoSee.NewPending(detectedKind, detectedBucket, now);
                    data.PendingLongTimeNoSee = existing;
                    dirty = true;
                }
                if (dirty) this.SaveLocked(data);
                if (existing == null) return result;
                result.Pending = existing.Clone();
                result.Claimed = this.longTimeNoSeeInFlight.Add(uuid);
                return result;
            }
        }

        // 生成をやめた (黙る判断・エラー等) ときの確保解放。
        // 迎え待ち自体は残り、回数も消費しない。
        public void ReleaseLongTimeNoSeeClaim(UUID uuid) {
            lock (this.lockObject) {
                this.longTimeNoSeeInFlight.Remove(uuid);
            }
        }

        // 送信済み返答の結果で迎え待ちを進める。
        // 迎えが出ていれば完了、期限切れ・回数切れは消し、
        // それ以外は残り回数を減らして持ち越す。
        // state: completed / carry / expired / none
        public string ResolveLongTimeNoSee(UUID uuid, LongTimeNoSeePending expected,
                bool greeted, DateTime now, out int remaining) {
            lock (this.lockObject) {
                this.longTimeNoSeeInFlight.Remove(uuid);
                remaining = 0;
                var data = this.LoadLocked(uuid);
                var existing = data.PendingLongTimeNoSee;
                if (!LongTimeNoSee.SamePending(existing, expected)) return "none";
                if (greeted) {
                    data.PendingLongTimeNoSee = null;
                    this.SaveLocked(data);
                    return "completed";
                }
                if (LongTimeNoSee.IsExpired(existing, now)) {
                    data.PendingLongTimeNoSee = null;
                    this.SaveLocked(data);
                    return "expired";
                }
                existing!.AttemptsLeft--;
                if (existing.AttemptsLeft <= 0) {
                    data.PendingLongTimeNoSee = null;
                    this.SaveLocked(data);
                    return "expired";
                }
                remaining = existing.AttemptsLeft;
                this.SaveLocked(data);
                return "carry";
            }
        }

        public void Clear(UUID uuid) {
            lock (this.lockObject) {
                this.cache.Remove(uuid);
                this.compacting.Remove(uuid);
                this.longTimeNoSeeInFlight.Remove(uuid);
                this.saveBlocked.Remove(uuid);
                try {
                    string path = this.FilePath(uuid);
                    if (File.Exists(path)) File.Delete(path);
                    // 退避した壊れたファイルも個人の記憶なので一緒に消す。
                    if (Directory.Exists(this.directory)) {
                        foreach (string old in Directory.GetFiles(this.directory,
                                uuid.ToString() + ".json.corrupt-*"))
                            File.Delete(old);
                    }
                } catch (Exception e) {
                    Console.WriteLine("ChatMemory delete error: " + e.GetType().Name);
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
                data.Summary = IntentCatalog.NeutralizeTags(newSummary.Trim());
                this.SaveLocked(data);
                Console.WriteLine("ChatMemory compacted: summary=" + data.Summary.Length + "chars turns=" + data.Turns.Count);
            }
        }

        public void CancelCompaction(UUID uuid) {
            lock (this.lockObject) {
                this.compacting.Remove(uuid);
            }
        }
    }
}
