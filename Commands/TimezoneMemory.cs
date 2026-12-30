using LibreMetaverse;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SecondBot.Client {

    // 相手のタイムゾーン (UTCオフセット) を会話の中の発言から拾って覚える
    // (issue #145 の続き)。誕生日・レズデイのお祝い判定と時間帯挨拶を
    // 相手の現地時間に合わせるため。
    //
    // - コマンド式ではなく自然な発言から拾う。こちらから聞き出さない。
    //   言語だけからの推定はしない (英語話者=アメリカとは限らない)。
    // - 都市名は言語ファイルの表で標準時のオフセットに変換する (夏時間は考慮しない)。
    // - 抽出パターンは言語ファイル (lang/*.json の extract) 側にあり、
    //   全言語分を和集合で使う。言語ファイル追加でその言語にも対応する。
    // - 「こっちは今深夜」のような時間帯の申告からは大まかに推定する。
    // - 保存時は「○○で覚えたよ、違ったら教えてね」と一言添えて訂正を受け付ける。
    // - 「タイムゾーンを忘れて」で消せる。分からなければ日本時間で判定する。
    //
    // ファイル: memory/timezones.json (壊れたJSONは無視して前の内容を保つ)

    public class TimezoneEntry {
        public string DisplayName { get; set; } = "";
        public int OffsetMinutes { get; set; }
        // 覚えた根拠の表示名 (都市名 or "UTC+1" 等)。返答の一言に使う。
        public string Label { get; set; } = "";
        public string Updated { get; set; } = "";
    }

    public class TimezonesFile {
        public Dictionary<string, TimezoneEntry> Timezones { get; set; } = new Dictionary<string, TimezoneEntry>();
    }

    public class TimezoneMemoryStore {
        public const int MaxEntries = 500;
        public const int JapanOffsetMinutes = 9 * 60;

        private readonly string path;
        private readonly object lockObject = new object();
        private TimezonesFile data = new TimezonesFile();
        private DateTime mtime = DateTime.MinValue;
        // 壊れたファイルの退避に失敗した間は保存を止める (issue #191)。
        // ファイルが直されるか消えれば次の読み直しで解除する。
        private bool saveBlocked = false;
        private DateTime blockedMtime = DateTime.MinValue;
        private string? blockedHash = null;
        // ファイルが存在したことがあるか (外部削除の検知用) と、
        // 退避・削除で意図的に無い状態か (外部削除と区別する)。
        private bool fileSeen = false;
        private bool expectMissing = false;
        // 停止解除で即保存したファイルのハッシュ。これと同じ間は
        // 自分の保存なので合流完了にせず snapshot を保持する。
        private string? pendingMergeSavedHash = null;
        // 保存停止に入った時点の内容。停止中の変更を修復後の
        // 読み直しで消さないよう差分合流の基準にする (issue #200)。
        private Dictionary<string, TimezoneEntry>? blockedSnapshot = null;

        public TimezoneMemoryStore(string memoryDirectory) {
            this.path = Path.Combine(memoryDirectory, "timezones.json");
        }

        internal static bool IsValidOffset(int offsetMinutes) =>
            offsetMinutes >= -12 * 60 && offsetMinutes <= 14 * 60;

        internal static string FormatOffset(int offsetMinutes) {
            int abs = Math.Abs(offsetMinutes);
            string sign = offsetMinutes < 0 ? "-" : "+";
            int hours = abs / 60;
            int minutes = abs % 60;
            return minutes == 0
                ? "UTC" + sign + hours
                : "UTC" + sign + hours + ":" + minutes.ToString("D2");
        }

        // 相手の現地時間。オフセット不明なら日本時間。
        internal static DateTime LocalNow(DateTime utcNow, int? offsetMinutes) =>
            utcNow.AddMinutes(offsetMinutes ?? JapanOffsetMinutes);

        private void ReloadLocked() {
            if (!File.Exists(this.path)) {
                if (this.saveBlocked) {
                    // 壊れたファイルが消されたら保存停止を解除し、メモリ
                    // 内容を即保存する。snapshot は合流完了 (次に外部
                    // ファイルを読み込む) まで保持し、その後の復元で
                    // 停止中の変更が消えないようにする (issue #200)。
                    this.saveBlocked = false;
                    this.blockedHash = null;
                    this.expectMissing = true;
                    this.SaveLocked();
                } else if (this.fileSeen && !this.expectMissing) {
                    // 通常時の外部削除はメモリも空へ戻す (issue #200)。
                    this.data = new TimezonesFile();
                    this.mtime = DateTime.MinValue;
                    this.fileSeen = false;
                    this.expectMissing = true;
                    this.blockedSnapshot = null;
                    this.pendingMergeSavedHash = null;
                }
                return;
            }
            this.expectMissing = false;
            this.fileSeen = true;
            DateTime current = File.GetLastWriteTimeUtc(this.path);
            if (!this.saveBlocked && current == this.mtime) {
                if (this.blockedSnapshot == null) return;
                if (CorruptJsonGuard.FileHash(this.path)
                        == this.pendingMergeSavedHash) return;
            }
            // 保存停止中はmtime一致でも中身が変わっていれば読み直す。
            // 同じ内容なら再試行しない (退避の連打・ログ連打防止)。
            if (this.saveBlocked && current == this.blockedMtime
                    && CorruptJsonGuard.FileHash(this.path) == this.blockedHash)
                return;
            try {
                var loaded = CorruptJsonGuard.LoadWithRetry<TimezonesFile>(
                    this.path, file => file.Timezones != null, "Timezones");
                loaded.Timezones = CorruptJsonGuard.NormalizeKeys(loaded.Timezones);
                int merged = 0;
                if (this.blockedSnapshot != null) {
                    merged = CorruptJsonGuard.MergePendingChanges(
                        this.blockedSnapshot, this.data.Timezones,
                        loaded.Timezones);
                    this.blockedSnapshot = null;
                    this.pendingMergeSavedHash = null;
                }
                this.data = loaded;
                this.mtime = current;
                this.saveBlocked = false;
                this.blockedHash = null;
                if (merged > 0) {
                    Console.WriteLine("TimezoneMemory merged " + merged
                        + " change(s) made while saving was blocked");
                    this.SaveLocked();
                }
            } catch (Exception e) {
                // 壊れたまま保存で上書きしないよう退避する。退避でき
                // なければ、ファイルが直されるか消えるまで保存を止める。
                if (CorruptJsonGuard.TryQuarantine(
                        this.path, "TimezoneMemory", e.GetType().Name)) {
                    this.mtime = DateTime.MinValue;
                    this.saveBlocked = false;
                    this.blockedHash = null;
                    this.expectMissing = true;
                    // メモリ内容を即保存し、snapshot は復元合流まで保持する。
                    this.SaveLocked();
                } else {
                    if (!this.saveBlocked)
                        this.blockedSnapshot = CorruptJsonGuard.CloneDictionary(
                            this.data.Timezones);
                    this.saveBlocked = true;
                    this.blockedMtime = current;
                    this.blockedHash = CorruptJsonGuard.FileHash(this.path);
                }
            }
        }

        private void SaveLocked() {
            if (this.saveBlocked) {
                this.ReloadLocked();
                if (this.saveBlocked) return;
            }
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(this.path)!);
                string json = JsonSerializer.Serialize(this.data, new JsonSerializerOptions { WriteIndented = true });
                string tmpPath = this.path + ".tmp";
                File.WriteAllText(tmpPath, json);
                if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) {
                    File.SetUnixFileMode(tmpPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
                File.Move(tmpPath, this.path, true);
                this.mtime = File.GetLastWriteTimeUtc(this.path);
                this.fileSeen = true;
                this.expectMissing = false;
                if (this.blockedSnapshot != null)
                    this.pendingMergeSavedHash =
                        CorruptJsonGuard.FileHash(this.path);
            } catch (Exception e) {
                Console.WriteLine("TimezoneMemory save error: " + e.GetType().Name);
            }
        }

        public TimezoneEntry? Get(UUID uuid) {
            lock (this.lockObject) {
                this.ReloadLocked();
                if (!this.data.Timezones.TryGetValue(uuid.ToString(), out var entry) || entry == null) return null;
                if (!IsValidOffset(entry.OffsetMinutes)) return null;
                return new TimezoneEntry {
                    DisplayName = entry.DisplayName ?? "",
                    OffsetMinutes = entry.OffsetMinutes,
                    Label = entry.Label ?? "",
                    Updated = entry.Updated ?? "",
                };
            }
        }

        // 同じオフセットなら何もしない (false)。
        public bool Set(UUID uuid, string displayName, int offsetMinutes, string label) {
            if (!IsValidOffset(offsetMinutes)) return false;
            lock (this.lockObject) {
                this.ReloadLocked();
                string key = uuid.ToString();
                if (!this.data.Timezones.TryGetValue(key, out var entry) || entry == null) {
                    if (this.data.Timezones.Count >= MaxEntries) return false;
                    entry = new TimezoneEntry();
                    this.data.Timezones[key] = entry;
                }
                if (entry.OffsetMinutes == offsetMinutes && (entry.Label ?? "").Length > 0) return false;
                entry.DisplayName = displayName;
                entry.OffsetMinutes = offsetMinutes;
                entry.Label = label;
                entry.Updated = DateTime.UtcNow.ToString("yyyy-MM-dd");
                this.SaveLocked();
                return true;
            }
        }

        public bool Clear(UUID uuid) {
            lock (this.lockObject) {
                this.ReloadLocked();
                if (!this.data.Timezones.Remove(uuid.ToString())) return false;
                this.SaveLocked();
                return true;
            }
        }
    }

    // 会話の中のタイムゾーンの手がかりを拾う。コマンド形式は要求しない。
    // 他人の話・質問・旅行の話は拾わない。言語だけでは推定しない。
    // 都市名表・時間帯の語・抽出パターンは言語ファイルの extract
    // セクションにあり、全言語分を和集合で使う (lang/fr.json を足せば
    // その言語でも拾える)。UTC/GMT の明示オフセットだけは言語に
    // 依らない表記なのでコード側で見る。
    public static class TimezoneParser {
        private static readonly Lazy<Lang> DefaultLang =
            new Lazy<Lang>(() => Lang.Load(null, null));

        internal static bool IsForgetRequest(string? message, Lang? lang = null) {
            string text = message ?? "";
            return Lang.MatchesAny(text,
                (lang ?? DefaultLang.Value).Patterns("extract.timezoneForget"));
        }

        // 手がかりがあれば (offsetMinutes, label)。なければ null。
        // utcNow は「こっちは今深夜」式の推定に使う。
        internal static (int OffsetMinutes, string Label)? Parse(
                string? message, DateTime utcNow, Lang? lang = null) {
            lang ??= DefaultLang.Value;
            string text = (message ?? "").Trim();
            if (text.Length == 0) return null;
            // 他人の話は拾わない
            if (Lang.MatchesAny(text, lang.Patterns("extract.timezoneExclude"))) return null;

            // 明示的なオフセット: 「UTC+1だよ」「I'm GMT-5」「こっちはUTC+5:30」
            // 日本語に接すると \b が効かないので前後は文字クラスで見る。
            Match match = Regex.Match(text,
                @"(?<![A-Za-z])(?:UTC|GMT)\s*([+-])\s*(\d{1,2})(?::(\d{2}))?(?!\d)", RegexOptions.IgnoreCase);
            if (match.Success) {
                int hours = int.Parse(match.Groups[2].Value);
                int minutes = match.Groups[3].Success ? int.Parse(match.Groups[3].Value) : 0;
                if (minutes < 60) {
                    int offset = (hours * 60 + minutes) * (match.Groups[1].Value == "-" ? -1 : 1);
                    if (TimezoneMemoryStore.IsValidOffset(offset)) {
                        return (offset, TimezoneMemoryStore.FormatOffset(offset));
                    }
                }
                return null;
            }

            // 都市名 + 居住の文脈: 「ロンドンに住んでる」「I live in London」
            // パターンの {city} を都市名表の語に置き換えて照合する。
            var residencePatterns = lang.Patterns("extract.cityResidence");
            foreach (var (name, offset) in lang.Numbers("extract.cities")) {
                foreach (string template in residencePatterns) {
                    string pattern = template.Replace("{city}", Regex.Escape(name));
                    if (Lang.MatchPattern(text, pattern) != null) return (offset, name);
                }
            }

            // 時間帯の申告: 「こっちは今深夜」「it's morning here」
            // 日本の話をしている場合は推定しない。
            // パターンの {period} を時間帯の語に置き換える。
            // {period:min2} は2文字以上の語だけ (「いい夜だね」のような
            // 一般的な言い方を1文字の語で拾わないため)。
            if (!Lang.MatchesAny(text, lang.Patterns("extract.timezonePeriodExclude"))) {
                var periodPatterns = lang.Patterns("extract.periodPatterns");
                foreach (var (word, hour) in lang.Numbers("extract.periods")) {
                    foreach (string template in periodPatterns) {
                        if (template.Contains("{period:min2}") && word.Length < 2) continue;
                        string pattern = template
                            .Replace("{period:min2}", Regex.Escape(word))
                            .Replace("{period}", Regex.Escape(word));
                        if (Lang.MatchPattern(text, pattern) != null) {
                            int offset = EstimateOffset(utcNow, hour);
                            return (offset, TimezoneMemoryStore.FormatOffset(offset));
                        }
                    }
                }
            }
            return null;
        }

        // 代表時刻からオフセットを推定する (1時間単位、-12〜+14に丸める)。
        internal static int EstimateOffset(DateTime utcNow, int localHour) {
            int offsetHours = localHour - utcNow.Hour;
            while (offsetHours > 14) offsetHours -= 24;
            while (offsetHours < -12) offsetHours += 24;
            return offsetHours * 60;
        }
    }
}
