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
        // 上書きで消さないよう、ファイルが直されるか消えるまで
        // 保存を止める (issue #182、修復時の合流は issue #200)。
        private readonly HashSet<UUID> saveBlocked = new HashSet<UUID>();
        // 保存停止に入った時点の内容と壊れたファイルのmtime。
        // 停止中に増えた会話を修復後の読み直しで消さないための基準。
        private readonly Dictionary<UUID, ChatMemoryData> blockedSnapshot = new();
        private readonly Dictionary<UUID, DateTime> blockedMtime = new();
        private readonly Dictionary<UUID, string?> blockedHash = new();
        // ファイルから読めた・保存できた相手。外部削除でキャッシュを
        // 破棄する判定に使う (issue #200)。
        private readonly HashSet<UUID> fileBacked = new HashSet<UUID>();
        // Clear の世代。要約開始時の世代と完了時が違えば、消した記憶を
        // 要約結果で復活させない (issue #200)。
        private readonly Dictionary<UUID, long> generations = new();
        private readonly Dictionary<UUID, long> compactionGenerations = new();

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
                if (this.saveBlocked.Contains(uuid))
                    return this.TryRecoverBlockedLocked(uuid, cached);
                // 外部削除されたらキャッシュも破棄して空へ戻す。
                if (this.fileBacked.Contains(uuid)
                        && !File.Exists(this.FilePath(uuid))) {
                    this.cache.Remove(uuid);
                    this.fileBacked.Remove(uuid);
                } else {
                    return cached;
                }
            }
            var data = new ChatMemoryData() { Uuid = uuid.ToString() };
            string path = this.FilePath(uuid);
            if (File.Exists(path)) {
                try {
                    // 外部編集の保存途中を壊れたと誤判定しないよう
                    // 短い間隔で数回試す (issue #195)
                    // {} を空記憶と誤認しないよう必須キーを検証する。
                    data = NormalizeLoaded(uuid,
                        CorruptJsonGuard.LoadWithRetry<ChatMemoryData>(
                            path, data => data.Turns != null, "Uuid"));
                    this.fileBacked.Add(uuid);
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
                        this.blockedSnapshot[uuid] = CloneData(data);
                        this.blockedMtime[uuid] = File.GetLastWriteTimeUtc(path);
                        this.blockedHash[uuid] = CorruptJsonGuard.FileHash(path);
                        Console.WriteLine("ChatMemory load error: quarantine failed reason="
                            + quarantineError.GetType().Name
                            + " (saving disabled for this partner until the file is fixed or removed)");
                    }
                }
            }
            this.cache[uuid] = data;
            return data;
        }


        private static ChatMemoryData CloneData(ChatMemoryData data) {
            string json = JsonSerializer.Serialize(data);
            return JsonSerializer.Deserialize<ChatMemoryData>(json)
                ?? new ChatMemoryData { Uuid = data.Uuid };
        }

        private static ChatMemoryData NormalizeLoaded(UUID uuid, ChatMemoryData data) {
            data.Uuid = uuid.ToString();
            data.Turns = (data.Turns ?? new List<ChatMemoryTurn>())
                .Where(turn => turn != null).ToList();
            if (data.Summary == null) data.Summary = "";
            if (data.PendingLongTimeNoSee != null) {
                data.PendingLongTimeNoSee.Kind ??= "";
                data.PendingLongTimeNoSee.Bucket ??= "";
                data.PendingLongTimeNoSee.DetectedAt ??= "";
            }
            return data;
        }

        // 保存停止中にファイルが直された・消されたら、停止中に増えた
        // 会話を修復後ファイルへ合流して保存を再開する (issue #200)。
        // 呼び出し側で lockObject を保持していること。
        private ChatMemoryData TryRecoverBlockedLocked(UUID uuid, ChatMemoryData cached) {
            string path = this.FilePath(uuid);
            if (!File.Exists(path)) {
                this.saveBlocked.Remove(uuid);
                this.blockedSnapshot.Remove(uuid);
                this.blockedMtime.Remove(uuid);
                this.blockedHash.Remove(uuid);
                this.SaveLocked(cached);
                return cached;
            }
            DateTime current = File.GetLastWriteTimeUtc(path);
            // 保存停止中はmtime一致でも中身が変わっていれば読み直す。
            if (this.blockedMtime.TryGetValue(uuid, out var blockedAt)
                    && current == blockedAt
                    && CorruptJsonGuard.FileHash(path)
                        == (this.blockedHash.TryGetValue(uuid, out var hash)
                            ? hash : null))
                return cached;
            ChatMemoryData loaded;
            try {
                loaded = NormalizeLoaded(uuid,
                    CorruptJsonGuard.LoadWithRetry<ChatMemoryData>(
                        path, data => data.Turns != null, "Uuid"));
            } catch (Exception e) {
                // まだ壊れている。退避できればメモリ上の記憶で再開し、
                // できなければ新しいmtimeで保存停止を続ける。
                try {
                    this.QuarantineCorruptFile(uuid, path);
                    Console.WriteLine("ChatMemory load error: quarantined corrupt file reason="
                        + e.GetType().Name);
                    this.saveBlocked.Remove(uuid);
                    this.blockedSnapshot.Remove(uuid);
                    this.blockedMtime.Remove(uuid);
                    this.blockedHash.Remove(uuid);
                    this.SaveLocked(cached);
                } catch (Exception quarantineError) {
                    this.blockedMtime[uuid] = current;
                    this.blockedHash[uuid] = CorruptJsonGuard.FileHash(path);
                    Console.WriteLine("ChatMemory load error: quarantine failed reason="
                        + quarantineError.GetType().Name
                        + " (saving disabled for this partner until the file is fixed or removed)");
                }
                return cached;
            }
            // 合流: 修復後ファイルの会話の後ろへ、停止中に増えた往復を
            // 重複を除いて足す。要約・迎え待ちは停止中に変わっていれば
            // メモリ側を優先する。
            this.blockedSnapshot.TryGetValue(uuid, out var snapshot);
            var seen = new HashSet<string>(loaded.Turns.Select(
                t => t.Time + "\n" + t.User + "\n" + t.Assistant));
            int merged = 0;
            foreach (var turn in cached.Turns) {
                string key = turn.Time + "\n" + turn.User + "\n" + turn.Assistant;
                if (seen.Add(key)) {
                    loaded.Turns.Add(turn);
                    merged++;
                }
            }
            if (snapshot == null || cached.Summary != snapshot.Summary)
                loaded.Summary = cached.Summary;
            if (cached.Name != null && cached.Name.Length > 0)
                loaded.Name = cached.Name;
            loaded.ManualVersionOffered = Math.Max(
                loaded.ManualVersionOffered, cached.ManualVersionOffered);
            string cachedPending = JsonSerializer.Serialize(cached.PendingLongTimeNoSee);
            string snapshotPending = JsonSerializer.Serialize(snapshot?.PendingLongTimeNoSee);
            if (cachedPending != snapshotPending)
                loaded.PendingLongTimeNoSee = cached.PendingLongTimeNoSee;
            this.cache[uuid] = loaded;
            this.fileBacked.Add(uuid);
            this.saveBlocked.Remove(uuid);
            this.blockedSnapshot.Remove(uuid);
            this.blockedMtime.Remove(uuid);
            this.blockedHash.Remove(uuid);
            if (merged > 0)
                Console.WriteLine("ChatMemory merged " + merged
                    + " turn(s) made while saving was blocked");
            this.SaveLocked(loaded);
            return loaded;
        }

        // 壊れた記憶ファイルを日時付きの名前へ移動し、世代上限を
        // 超えた古い退避を消す。呼び出し側で lockObject を保持していること。
        private void QuarantineCorruptFile(UUID uuid, string path) {
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            string quarantinePath = path + ".corrupt-" + stamp;
            for (int suffix = 2; File.Exists(quarantinePath); suffix++)
                quarantinePath = path + ".corrupt-" + stamp + "-" + suffix;
            File.Move(path, quarantinePath);
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) {
                try {
                    File.SetUnixFileMode(quarantinePath,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite);
                } catch {
                    // 権限をそろえられなくても退避自体は成立させる
                }
            }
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
                if (UUID.TryParse(data.Uuid, out var savedUuid))
                    this.fileBacked.Add(savedUuid);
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
                // 世代を進め、進行中の要約が完了しても復活させない。
                this.generations[uuid] =
                    (this.generations.TryGetValue(uuid, out var gen) ? gen : 0) + 1;
                this.cache.Remove(uuid);
                this.fileBacked.Remove(uuid);
                this.compacting.Remove(uuid);
                this.longTimeNoSeeInFlight.Remove(uuid);
                this.saveBlocked.Remove(uuid);
                this.blockedSnapshot.Remove(uuid);
                this.blockedMtime.Remove(uuid);
                this.blockedHash.Remove(uuid);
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
                this.compactionGenerations[uuid] =
                    this.generations.TryGetValue(uuid, out var gen) ? gen : 0;
                return (data.Summary, foldTurns, foldCount);
            }
        }

        // 要約結果を反映する。要約中に増えた会話は消さない。
        public void CompleteCompaction(UUID uuid, int foldCount, string newSummary) {
            lock (this.lockObject) {
                this.compacting.Remove(uuid);
                // Clear を挟んだ要約結果は捨てる (記憶を復活させない)。
                if (this.compactionGenerations.TryGetValue(uuid, out var startedGen)) {
                    this.compactionGenerations.Remove(uuid);
                    long currentGen = this.generations.TryGetValue(uuid, out var gen)
                        ? gen : 0;
                    if (startedGen != currentGen) return;
                }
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
                this.compactionGenerations.Remove(uuid);
            }
        }
    }
}
