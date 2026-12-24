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
    // - 都市名は固定表で標準時のオフセットに変換する (夏時間は考慮しない)。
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
            try {
                if (!File.Exists(this.path)) return;
                DateTime current = File.GetLastWriteTimeUtc(this.path);
                if (current == this.mtime) return;
                var loaded = JsonSerializer.Deserialize<TimezonesFile>(File.ReadAllText(this.path));
                if (loaded != null && loaded.Timezones != null) {
                    this.data = loaded;
                    this.mtime = current;
                }
            } catch (Exception e) {
                Console.WriteLine("TimezoneMemory load error: " + e.Message);
            }
        }

        private void SaveLocked() {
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
            } catch (Exception e) {
                Console.WriteLine("TimezoneMemory save error: " + e.Message);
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
    public static class TimezoneParser {
        // 都市名 → 標準時のUTCオフセット (分)。夏時間は考慮しない。
        private static readonly (string Name, int OffsetMinutes)[] Cities = {
            ("東京", 540), ("大阪", 540), ("日本", 540), ("ソウル", 540),
            ("北京", 480), ("上海", 480), ("香港", 480), ("台北", 480),
            ("シンガポール", 480), ("マニラ", 480), ("パース", 480),
            ("バンコク", 420), ("ジャカルタ", 420), ("ハノイ", 420),
            ("デリー", 330), ("ムンバイ", 330),
            ("カラチ", 300),
            ("ドバイ", 240),
            ("モスクワ", 180), ("イスタンブール", 180),
            ("カイロ", 120), ("アテネ", 120), ("ヘルシンキ", 120),
            ("パリ", 60), ("ベルリン", 60), ("ローマ", 60), ("マドリード", 60),
            ("アムステルダム", 60), ("ストックホルム", 60),
            ("ロンドン", 0), ("レイキャビク", 0),
            ("サンパウロ", -180),
            ("ニューヨーク", -300), ("トロント", -300),
            ("シカゴ", -360),
            ("デンバー", -420),
            ("ロサンゼルス", -480), ("サンフランシスコ", -480),
            ("シアトル", -480), ("バンクーバー", -480),
            ("アンカレッジ", -540),
            ("ホノルル", -600),
            ("シドニー", 600),
            ("オークランド", 720),
            ("tokyo", 540), ("osaka", 540), ("japan", 540), ("seoul", 540),
            ("beijing", 480), ("shanghai", 480), ("hong kong", 480), ("taipei", 480),
            ("singapore", 480), ("manila", 480), ("perth", 480),
            ("bangkok", 420), ("jakarta", 420), ("hanoi", 420),
            ("delhi", 330), ("mumbai", 330),
            ("karachi", 300),
            ("dubai", 240),
            ("moscow", 180), ("istanbul", 180),
            ("cairo", 120), ("athens", 120), ("helsinki", 120),
            ("paris", 60), ("berlin", 60), ("rome", 60), ("madrid", 60),
            ("amsterdam", 60), ("stockholm", 60),
            ("london", 0), ("reykjavik", 0),
            ("sao paulo", -180), ("são paulo", -180),
            ("new york", -300), ("toronto", -300),
            ("chicago", -360),
            ("denver", -420),
            ("los angeles", -480), ("san francisco", -480),
            ("seattle", -480), ("vancouver", -480),
            ("anchorage", -540),
            ("honolulu", -600),
            ("sydney", 600),
            ("auckland", 720),
        };

        // 「こっちは今○○」の時間帯 → 代表時刻 (時)。大まかな推定用。
        private static readonly (string Word, int Hour)[] PeriodsJa = {
            ("真夜中", 0), ("深夜", 1), ("夜中", 23),
            ("朝", 8), ("午前中", 10), ("昼", 13), ("午後", 15),
            ("夕方", 17), ("夜", 21),
        };
        private static readonly (string Word, int Hour)[] PeriodsEn = {
            ("past midnight", 0), ("late night", 1), ("middle of the night", 1),
            ("morning", 8), ("noon", 12), ("afternoon", 15),
            ("evening", 19), ("night", 22),
        };

        internal static bool IsForgetRequest(string? message) {
            string text = message ?? "";
            return Regex.IsMatch(text, @"タイムゾーンを?忘れて")
                || Regex.IsMatch(text, @"forget my time ?zone", RegexOptions.IgnoreCase);
        }

        // 手がかりがあれば (offsetMinutes, label)。なければ null。
        // utcNow は「こっちは今深夜」式の推定に使う。
        internal static (int OffsetMinutes, string Label)? Parse(string? message, DateTime utcNow) {
            string text = (message ?? "").Trim();
            if (text.Length == 0) return null;
            // 他人の話は拾わない
            if (Regex.IsMatch(text, @"(彼|彼女|あの人|あいつ|友達|友人|母|父|兄|姉|弟|妹|娘|息子|妻|夫|旦那|嫁|子供|子ども)は")) return null;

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
            foreach (var (name, offset) in Cities) {
                bool ascii = name.All(c => c < 128);
                bool hit = ascii
                    ? Regex.IsMatch(text,
                        @"\b(?:i live in|i'?m in|i am in|based in)\s+" + Regex.Escape(name) + @"\b",
                        RegexOptions.IgnoreCase)
                    : Regex.IsMatch(text,
                            Regex.Escape(name) + @"(に住|在住|にいる|から参加)")
                        || Regex.IsMatch(text,
                            @"(こっちは|こちらは|私は|僕は|俺は|わたしは).{0,4}" + Regex.Escape(name));
                if (hit) return (offset, name);
            }

            // 時間帯の申告: 「こっちは今深夜」「it's morning here」
            // 日本の話をしている場合は推定しない。
            if (!Regex.IsMatch(text, @"日本|japan", RegexOptions.IgnoreCase)) {
                foreach (var (word, hour) in PeriodsJa) {
                    // 「夜」は「深夜」「夜中」に含まれるので長い語を先に判定する
                    // (ループ順)。朝・昼・夜の1文字は「いい夜だね」のような
                    // 一般的な言い方と区別するため、こっち/今の文脈を必須にする。
                    bool hit = Regex.IsMatch(text,
                            @"(こっち|こちら|今は|いまは).{0,6}" + word + @"(?!勤)")
                        || (word.Length > 1
                            && Regex.IsMatch(text, word + @"(だよ|です|だね|なんだ)"));
                    if (hit) {
                        int offset = EstimateOffset(utcNow, hour);
                        return (offset, TimezoneMemoryStore.FormatOffset(offset));
                    }
                }
                foreach (var (word, hour) in PeriodsEn) {
                    if (Regex.IsMatch(text,
                            @"it'?s (?:already )?" + Regex.Escape(word) + @" (?:here|where i am)",
                            RegexOptions.IgnoreCase)) {
                        int offset = EstimateOffset(utcNow, hour);
                        return (offset, TimezoneMemoryStore.FormatOffset(offset));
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
