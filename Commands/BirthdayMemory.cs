using LibreMetaverse;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SecondBot.Client {

    // 相手が会話の中で教えてくれた誕生日 (月日だけ) と、プロフィールの
    // Born (レズデイ、アカウント作成日) の月日を覚えて当日にお祝いする
    // (issue #145)。
    //
    // - コマンド式ではなく自然な発言から拾う。こちらから聞き出さない。
    // - 年は保存しない (月日だけ)。数値として検証してから使う。
    // - IMで教えてもらった誕生日はIMでのみお祝いし、公開チャットで
    //   明かさない。公開チャットで教えてもらったものはどちらでも可。
    // - レズデイは公開情報なので公開チャットでもお祝いしてよい。
    // - お祝い済みの年をファイルに記録し、再起動後も年1回だけ。
    // - 「誕生日を忘れて」で誕生日を消せる (レズデイは公開情報のため対象外)。
    // - 抽出パターンは言語ファイル (lang/*.json の extract) 側にあり、
    //   全言語分を和集合で使う。言語ファイル追加でその言語にも対応する。
    //
    // ファイル: memory/birthdays.json (壊れたJSONは無視して前の内容を保つ)

    public class BirthdayEntry {
        public string DisplayName { get; set; } = "";
        public int Month { get; set; }
        public int Day { get; set; }
        // "im" = IMで教えてもらった (IMでのみお祝い) / "public" = 公開チャット
        public string Source { get; set; } = "";
        public int LastCelebratedYear { get; set; }
        public int RezMonth { get; set; }
        public int RezDay { get; set; }
        public int RezLastCelebratedYear { get; set; }
        public string Updated { get; set; } = "";
    }

    public class BirthdaysFile {
        public Dictionary<string, BirthdayEntry> Birthdays { get; set; } = new Dictionary<string, BirthdayEntry>();
    }

    public class BirthdayMemoryStore {
        public const int MaxEntries = 500;

        private readonly string path;
        private readonly object lockObject = new object();
        private BirthdaysFile data = new BirthdaysFile();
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
        private Dictionary<string, BirthdayEntry>? blockedSnapshot = null;

        public BirthdayMemoryStore(string memoryDirectory) {
            this.path = Path.Combine(memoryDirectory, "birthdays.json");
        }

        // 大文字キー重複の合流。Source=im (秘匿) を優先し、レズデイ等の
        // 欠けた項目はもう一方から補う (issue #200)。
        internal static BirthdayEntry MergeEntries(
                BirthdayEntry a, BirthdayEntry b) {
            var primary = a.Source == "im" ? a : b.Source == "im" ? b : b;
            var other = ReferenceEquals(primary, a) ? b : a;
            return new BirthdayEntry {
                DisplayName = (primary.DisplayName ?? "").Length > 0
                    ? primary.DisplayName : other.DisplayName,
                Month = primary.Month != 0 ? primary.Month : other.Month,
                Day = primary.Month != 0 ? primary.Day : other.Day,
                Source = a.Source == "im" || b.Source == "im"
                    ? "im" : primary.Source,
                LastCelebratedYear = Math.Max(
                    a.LastCelebratedYear, b.LastCelebratedYear),
                RezMonth = primary.RezMonth != 0 ? primary.RezMonth : other.RezMonth,
                RezDay = primary.RezMonth != 0 ? primary.RezDay : other.RezDay,
                RezLastCelebratedYear = Math.Max(
                    a.RezLastCelebratedYear, b.RezLastCelebratedYear),
                Updated = primary.Updated,
            };
        }

        // 保存停止中の変更と修復後ファイルの合流。どちらかが Source=im
        // なら im を維持し、公開側へ上書きされて秘匿が漏れないようにする。
        internal static BirthdayEntry ResolveMerge(
                BirthdayEntry memory, BirthdayEntry loaded) {
            if (loaded.Source == "im" && memory.Source != "im"
                    && memory.Month != 0) {
                var copy = MergeEntries(memory, memory);
                copy.Source = "im";
                return copy;
            }
            return memory;
        }

        internal static bool IsValidMonthDay(int month, int day) {
            if (month < 1 || month > 12 || day < 1) return false;
            int[] daysInMonth = { 31, 29, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31 };
            return day <= daysInMonth[month - 1];
        }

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
                    this.data = new BirthdaysFile();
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
                var loaded = CorruptJsonGuard.LoadWithRetry<BirthdaysFile>(
                    this.path, file => file.Birthdays != null, "Birthdays");
                loaded.Birthdays = CorruptJsonGuard.NormalizeKeys(loaded.Birthdays, MergeEntries);
                int merged = 0;
                if (this.blockedSnapshot != null) {
                    merged = CorruptJsonGuard.MergePendingChanges(
                        this.blockedSnapshot, this.data.Birthdays,
                        loaded.Birthdays, ResolveMerge);
                    this.blockedSnapshot = null;
                    this.pendingMergeSavedHash = null;
                }
                this.data = loaded;
                this.mtime = current;
                this.saveBlocked = false;
                this.blockedHash = null;
                if (merged > 0) {
                    Console.WriteLine("BirthdayMemory merged " + merged
                        + " change(s) made while saving was blocked");
                    this.SaveLocked();
                }
            } catch (Exception e) {
                // 壊れたまま保存で上書きしないよう退避する。退避でき
                // なければ、ファイルが直されるか消えるまで保存を止める。
                if (CorruptJsonGuard.TryQuarantine(
                        this.path, "BirthdayMemory", e.GetType().Name)) {
                    this.mtime = DateTime.MinValue;
                    this.saveBlocked = false;
                    this.blockedHash = null;
                    this.expectMissing = true;
                    // メモリ内容を即保存し、snapshot は復元合流まで保持する。
                    this.SaveLocked();
                } else {
                    if (!this.saveBlocked)
                        this.blockedSnapshot = CorruptJsonGuard.CloneDictionary(
                            this.data.Birthdays);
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
                Console.WriteLine("BirthdayMemory save error: " + e.GetType().Name);
            }
        }

        private BirthdayEntry? EntryLocked(UUID uuid, bool create) {
            this.ReloadLocked();
            string key = uuid.ToString();
            if (!this.data.Birthdays.TryGetValue(key, out var entry) || entry == null) {
                if (!create) return null;
                if (this.data.Birthdays.Count >= MaxEntries) return null;
                entry = new BirthdayEntry();
                this.data.Birthdays[key] = entry;
            }
            return entry;
        }

        public BirthdayEntry? Get(UUID uuid) {
            lock (this.lockObject) {
                var entry = this.EntryLocked(uuid, create: false);
                if (entry == null) return null;
                return new BirthdayEntry {
                    DisplayName = entry.DisplayName ?? "",
                    Month = entry.Month, Day = entry.Day,
                    Source = entry.Source ?? "",
                    LastCelebratedYear = entry.LastCelebratedYear,
                    RezMonth = entry.RezMonth, RezDay = entry.RezDay,
                    RezLastCelebratedYear = entry.RezLastCelebratedYear,
                    Updated = entry.Updated ?? "",
                };
            }
        }

        // 本人が教えてくれた誕生日を保存する。同じ月日なら何もしない (false)。
        public bool SetBirthday(UUID uuid, string displayName, int month, int day, bool fromIm) {
            if (!IsValidMonthDay(month, day)) return false;
            lock (this.lockObject) {
                var entry = this.EntryLocked(uuid, create: true);
                if (entry == null) return false;
                if (entry.Month == month && entry.Day == day) return false;
                entry.DisplayName = displayName;
                entry.Month = month;
                entry.Day = day;
                entry.Source = fromIm ? "im" : "public";
                // 今日がその日なら、保存直後の返答でお祝いできるよう
                // お祝い済み年はそのままにする (今年まだなら発動する)。
                entry.Updated = DateTime.UtcNow.ToString("yyyy-MM-dd");
                this.SaveLocked();
                return true;
            }
        }

        public bool ClearBirthday(UUID uuid) {
            lock (this.lockObject) {
                var entry = this.EntryLocked(uuid, create: false);
                if (entry == null || entry.Month == 0) return false;
                entry.Month = 0;
                entry.Day = 0;
                entry.Source = "";
                entry.LastCelebratedYear = 0;
                this.SaveLocked();
                return true;
            }
        }

        // プロフィールの Born から取れたレズデイの月日を保存する。
        public bool SetRezDay(UUID uuid, string displayName, int month, int day) {
            if (!IsValidMonthDay(month, day)) return false;
            lock (this.lockObject) {
                var entry = this.EntryLocked(uuid, create: true);
                if (entry == null) return false;
                if (entry.RezMonth == month && entry.RezDay == day) return false;
                if ((entry.DisplayName ?? "").Length == 0) entry.DisplayName = displayName;
                entry.RezMonth = month;
                entry.RezDay = day;
                entry.Updated = DateTime.UtcNow.ToString("yyyy-MM-dd");
                this.SaveLocked();
                return true;
            }
        }

        // 相手の現地時間 (不明なら日本時間) で今日が誕生日で、
        // このチャンネルでお祝いしてよいなら true。
        // true のときはお祝い済みとして記録する (年1回、再起動後も有効)。
        public bool TryCelebrateBirthday(UUID uuid, DateTime localNow, bool isIm) {
            lock (this.lockObject) {
                var entry = this.EntryLocked(uuid, create: false);
                if (entry == null) return false;
                if (!IsValidMonthDay(entry.Month, entry.Day)) return false;
                if (entry.Month != localNow.Month || entry.Day != localNow.Day) return false;
                if (entry.Source != "public" && !isIm) return false;
                if (entry.LastCelebratedYear == localNow.Year) return false;
                entry.LastCelebratedYear = localNow.Year;
                this.SaveLocked();
                return true;
            }
        }

        // 全員の控え (自分からIMでお祝いする定期チェック用)。
        public List<(UUID Uuid, BirthdayEntry Entry)> All() {
            lock (this.lockObject) {
                this.ReloadLocked();
                var result = new List<(UUID, BirthdayEntry)>();
                foreach (var pair in this.data.Birthdays) {
                    if (pair.Value == null || !UUID.TryParse(pair.Key, out var uuid)) continue;
                    var e = pair.Value;
                    result.Add((uuid, new BirthdayEntry {
                        DisplayName = e.DisplayName ?? "",
                        Month = e.Month, Day = e.Day, Source = e.Source ?? "",
                        LastCelebratedYear = e.LastCelebratedYear,
                        RezMonth = e.RezMonth, RezDay = e.RezDay,
                        RezLastCelebratedYear = e.RezLastCelebratedYear,
                        Updated = e.Updated ?? "",
                    }));
                }
                return result;
            }
        }

        // 相手の現地時間 (不明なら日本時間) で今日がレズデイなら true
        // (公開情報なのでチャンネル不問)。
        public bool TryCelebrateRezDay(UUID uuid, DateTime localNow) {
            lock (this.lockObject) {
                var entry = this.EntryLocked(uuid, create: false);
                if (entry == null) return false;
                if (!IsValidMonthDay(entry.RezMonth, entry.RezDay)) return false;
                if (entry.RezMonth != localNow.Month || entry.RezDay != localNow.Day) return false;
                if (entry.RezLastCelebratedYear == localNow.Year) return false;
                entry.RezLastCelebratedYear = localNow.Year;
                this.SaveLocked();
                return true;
            }
        }
    }

    // 会話の中の自然な誕生日の申告を拾う。コマンド形式は要求しない。
    // 他人の誕生日 (「○○の誕生日は…」) や質問は拾わない。
    // 抽出パターンは言語ファイルの extract セクションにあり、全言語分を
    // 和集合で使う (lang/fr.json を足せばその言語でも拾える)。
    public static class BirthdayParser {
        private static readonly Lazy<Lang> DefaultLang =
            new Lazy<Lang>(() => Lang.Load(null, null));

        internal static bool IsForgetRequest(string? message, Lang? lang = null) {
            string text = message ?? "";
            return Lang.MatchesAny(text,
                (lang ?? DefaultLang.Value).Patterns("extract.birthdayForget"));
        }

        // 申告があれば (month, day)。なければ null。localNow は相手の現地時間で「今日/明日誕生日」用。
        internal static (int Month, int Day)? Parse(string? message, DateTime localNow, Lang? lang = null) {
            lang ??= DefaultLang.Value;
            string text = (message ?? "").Trim();
            if (text.Length == 0) return null;
            // 質問・否定・他人の話は拾わない
            if (Lang.MatchesAny(text, lang.Patterns("extract.birthdayExclude"))) return null;

            // 「今日誕生日」「明日誕生日なんだ」(両方出てきたら明日を優先)
            if (Lang.MatchesAny(text, lang.Patterns("extract.birthdayTomorrow"))) {
                DateTime date = localNow.AddDays(1);
                return (date.Month, date.Day);
            }
            if (Lang.MatchesAny(text, lang.Patterns("extract.birthdayToday"))) {
                return (localNow.Month, localNow.Day);
            }
            // 数値の月日。birthdayMonthDay はグループ1=月・2=日、
            // birthdayDayMonth は1=日・2=月 (日/月順の言語用)。
            foreach (var (key, dayFirst) in new[] {
                    ("extract.birthdayMonthDay", false),
                    ("extract.birthdayDayMonth", true) }) {
                foreach (string pattern in lang.Patterns(key)) {
                    Match? match = Lang.MatchPattern(text, pattern);
                    if (match == null || match.Groups.Count < 3) continue;
                    if (!int.TryParse(match.Groups[1].Value, out int first)
                        || !int.TryParse(match.Groups[2].Value, out int second)) continue;
                    int month = dayFirst ? second : first;
                    int day = dayFirst ? first : second;
                    return BirthdayMemoryStore.IsValidMonthDay(month, day) ? (month, day) : null;
                }
            }
            // 月名 + 日。birthdayMonthNameDay はグループ1=月名・2=日、
            // birthdayDayMonthName は1=日・2=月名。
            var monthNames = lang.Numbers("extract.monthNames");
            foreach (var (key, dayFirst) in new[] {
                    ("extract.birthdayMonthNameDay", false),
                    ("extract.birthdayDayMonthName", true) }) {
                foreach (string pattern in lang.Patterns(key)) {
                    Match? match = Lang.MatchPattern(text, pattern);
                    if (match == null || match.Groups.Count < 3) continue;
                    string name = match.Groups[dayFirst ? 2 : 1].Value;
                    if (!int.TryParse(match.Groups[dayFirst ? 1 : 2].Value, out int day)) continue;
                    int month = 0;
                    foreach (var (monthName, number) in monthNames) {
                        if (string.Equals(monthName, name, StringComparison.OrdinalIgnoreCase)) {
                            month = number;
                            break;
                        }
                    }
                    return month >= 1 && BirthdayMemoryStore.IsValidMonthDay(month, day)
                        ? (month, day) : null;
                }
            }
            return null;
        }

        // プロフィールの Born 文字列から月日だけ取り出す (年は使わない)。
        // 想定形式: "2007-06-15" / "6/15/2007" / "15/6/2007" は区別できないため
        // スラッシュ形式は月/日/年として読む (SLの表示は米国式)。
        internal static (int Month, int Day)? ParseBornOn(string? bornOn) {
            string text = (bornOn ?? "").Trim();
            if (text.Length == 0) return null;
            Match match = Regex.Match(text, @"^(\d{4})-(\d{1,2})-(\d{1,2})");
            if (match.Success) {
                int month = int.Parse(match.Groups[2].Value);
                int day = int.Parse(match.Groups[3].Value);
                return BirthdayMemoryStore.IsValidMonthDay(month, day) ? (month, day) : null;
            }
            match = Regex.Match(text, @"^(\d{1,2})/(\d{1,2})/(\d{4})");
            if (match.Success) {
                int month = int.Parse(match.Groups[1].Value);
                int day = int.Parse(match.Groups[2].Value);
                return BirthdayMemoryStore.IsValidMonthDay(month, day) ? (month, day) : null;
            }
            match = Regex.Match(text, @"^(\d{1,2})-(\d{1,2})-(\d{4})");
            if (match.Success) {
                int month = int.Parse(match.Groups[1].Value);
                int day = int.Parse(match.Groups[2].Value);
                return BirthdayMemoryStore.IsValidMonthDay(month, day) ? (month, day) : null;
            }
            return null;
        }
    }

    // 近くにいない相手へ、自分からIMでお祝いする判定 (issue #145 の続き)。
    // その人の現地時間で当日の夜 (20時以降) になってもまだお祝いして
    // いなければ、IMでお祝いを送る。
    // - SLフレンド: オンラインが見えるので、オンラインのときだけ送る。
    //   オフラインならその日は諦める (溜めて遅れて届けない)。
    // - フレンドじゃない人: オンラインか分からないのでIMで送っておく
    //   (次にログインしたときに届く)。対象は自分で誕生日を教えてくれた人と、
    //   話したことがある人 (レズデイ) に限る。
    // 会話の中で既にお祝い済み (LastCelebratedYear が今年) なら送らない。
    public static class ProactiveCelebration {
        // 現地時間でこの時刻を過ぎたら「日が終わりに近い」とみなす。
        public const int SendFromHour = 20;

        public enum Decision { None, SendBirthday, SendRezDay, FriendOffline }

        internal static Decision Decide(BirthdayEntry entry, DateTime localNow,
                bool isSlFriend, bool isOnline, bool hasTalked) {
            if (localNow.Hour < SendFromHour) return Decision.None;
            bool birthdayDue = BirthdayMemoryStore.IsValidMonthDay(entry.Month, entry.Day)
                && entry.Month == localNow.Month && entry.Day == localNow.Day
                && entry.LastCelebratedYear != localNow.Year;
            bool rezDayDue = hasTalked
                && BirthdayMemoryStore.IsValidMonthDay(entry.RezMonth, entry.RezDay)
                && entry.RezMonth == localNow.Month && entry.RezDay == localNow.Day
                && entry.RezLastCelebratedYear != localNow.Year;
            if (!birthdayDue && !rezDayDue) return Decision.None;
            if (isSlFriend && !isOnline) return Decision.FriendOffline;
            return birthdayDue ? Decision.SendBirthday : Decision.SendRezDay;
        }

        // お祝い文。相手の言語は保存していないので日英併記で温かく。
        internal static string BirthdayMessage(string displayName) =>
            "お誕生日おめでとう！🎂 素敵な一年になりますように。Happy birthday! Wishing you a wonderful year ahead!";

        internal static string RezDayMessage(string displayName) =>
            "今日はレズデイだね、おめでとう！🎉 Happy Rez Day! Congratulations on your Second Life anniversary!";
    }
}
