using System.Text.Json;
using System.Text.RegularExpressions;

namespace SecondBot.Client {
    // JSON言語ファイル (lang/ja.json, lang/en.json) による文字列管理。
    // .resx は単一ファイル発行と相性が悪いので使わない。
    // BOTフォルダの lang/<言語>.json があれば同梱版より優先し、
    // 欠けたキーは日本語へフォールバックする。利用者が翻訳を足せる形。
    // ログは運用者向けなので対象外 (日本語のまま)。
    public class Lang {
        public string Language { get; }

        // 読み込み済み言語ファイル一式のスナップショット。再読み込み
        // (issue #200) では丸ごと差し替えるので、参照側は途中の状態を
        // 見ない。
        private sealed class Snapshot {
            public Dictionary<string, string> Strings = new();
            public Dictionary<string, List<string>> Arrays = new();
            // 数値表 (都市名→UTCオフセット分、時間帯の語→代表時刻、月名→月番号)。
            // 全言語ファイル分を出現順に保持する (抽出は先に書かれた方を優先)。
            public List<(string Key, int Value)> Numbers = new();
            // 言語ごとの文字列。相手の発言言語で返したい定型文
            // (記憶消去の返答等) を GetFor で引くために持つ。
            public Dictionary<string, Dictionary<string, string>> ByLanguage = new();
            // 言語ごとの配列。話題プールのように言語別に選びたいものと、
            // 伝言パターンのように「どの言語のパターンに当たったか」で
            // 返答言語を決めたいもののために持つ。
            public Dictionary<string, Dictionary<string, List<string>>> ArraysByLanguage = new();
        }

        private volatile Snapshot snapshot;
        // 再読み込み用 (issue #200)。FromJson 生成時は null で再読み込みしない。
        private readonly string? botDir;
        private string? signature;
        private readonly object reloadLock = new object();
        private readonly ConfigReloadGate reloadGate = new ConfigReloadGate();
        // 列挙失敗などの個別ログ間引き用 (2秒ごとの連打防止、issue #200)
        private readonly ConfigReloadGate listLogGate = new ConfigReloadGate();
        private DateTime lastCheckAt = DateTime.MinValue;
        // 再読み込み判定の間隔。会話のたびに全ファイルを見に行かない。
        internal TimeSpan ReloadCheckInterval = TimeSpan.FromSeconds(2);
        // 差し替えのたびに増える。コマンドキーワード表のように
        // 外でキャッシュしている側が作り直し判定に使う。
        public int Version { get; private set; }

        private Lang(string language, Snapshot snapshot,
                string? botDir = null, string? signature = null) {
            this.Language = language;
            this.snapshot = snapshot;
            this.botDir = botDir;
            this.signature = signature;
        }

        // 言語コードの正規化。不明・空は日本語。将来の言語追加に備え
        // 英字とハイフンの短いコードはそのまま受ける (ファイルが無ければ
        // 全キー日本語フォールバックになる)。
        internal static string Normalize(string? input) {
            string s = (input ?? "").Trim().ToLowerInvariant();
            if (s is "english" or "2") return "en";
            if (s.Length is >= 2 and <= 10
                && s.All(c => (c >= 'a' && c <= 'z') || c == '-')) return s;
            return "ja";
        }

        // botDir があれば <botDir>/lang/<言語>.json を優先する。
        // 同梱版は実行ファイル直下とカレントの lang/ を探す。
        // 生成後もファイルの変更を検知して再読み込みする (issue #200)。
        public static Lang Load(string? language, string? botDir) {
            string lang = Normalize(language);
            var snapshot = BuildSnapshot(lang, botDir, out _);
            return new Lang(lang, snapshot, botDir, ComputeSignature(lang, botDir));
        }

        // 言語ファイル一式の署名 (パス・mtime・サイズ)。追加・削除・
        // 編集のどれでも変わる。
        private static string ComputeSignature(string lang, string? botDir,
                Action<string>? reportError = null) {
            var parts = new List<string>();
            // 列挙失敗も「失敗」として扱い、再読み込み時は前の文面を保持する。
            bool anyFailed = false;
            void TrackError(string message) {
                anyFailed = true;
                Report(reportError, message);
            }
            foreach (string code in DiscoverCodes(lang, botDir, TrackError)) {
                foreach (string? path in CandidatePaths(code, botDir, reportError)) {
                    if (path == null) continue;
                    try {
                        var info = new FileInfo(path);
                        parts.Add(info.Exists
                            ? path + "|" + info.LastWriteTimeUtc.Ticks + "|" + info.Length
                            : path + "|missing");
                    } catch {
                        parts.Add(path + "|unreadable");
                    }
                }
            }
            return string.Join("\n", parts);
        }

        // ファイルが変わっていたら再読み込みする。壊れた編集では前の
        // 文面全体を保持し、例外ログはゲートで間引く (issue #200)。
        // 削除は意図した変更として反映する。
        internal void ReloadIfChanged(bool force = false) {
            if (this.signature == null) return;
            DateTime now = DateTime.UtcNow;
            if (!force && now - this.lastCheckAt < this.ReloadCheckInterval) return;
            lock (this.reloadLock) {
                now = DateTime.UtcNow;
                if (!force && now - this.lastCheckAt < this.ReloadCheckInterval) return;
                this.lastCheckAt = now;
                try {
                    // 列挙失敗のログはゲートで間引く (2秒ごとの連打防止)。
                    bool listFailed = false;
                    void ReportListError(string message) {
                        listFailed = true;
                        if (this.listLogGate.ShouldLogFailure(message, now))
                            Console.WriteLine(message);
                    }
                    string current = ComputeSignature(
                        this.Language, this.botDir, ReportListError);
                    if (!listFailed) this.listLogGate.Reset();
                    if (current == this.signature) return;
                    // ゲートキーは最大mtimeでなく署名文字列そのもの。
                    // 古いファイルの編集 (mtimeが最大でない) も取りこぼさない。
                    if (!this.reloadGate.ShouldAttempt(current, now)) return;
                    var errors = new List<string>();
                    var next = BuildSnapshot(this.Language, this.botDir,
                        out bool failed, errors.Add);
                    if (failed) {
                        if (this.reloadGate.Failed(current, now)) {
                            foreach (string error in errors)
                                Console.WriteLine(error);
                            Console.WriteLine(
                                "lang: reload failed, keeping previous strings");
                        }
                        return;
                    }
                    this.snapshot = next;
                    this.signature = current;
                    this.Version++;
                    this.reloadGate.Succeeded(current);
                    Console.WriteLine("lang: reloaded language files");
                } catch (Exception ex) {
                    // GetCurrentDirectory 等の例外でも前の文面を保持する。
                    if (this.reloadGate.Failed(
                            "exception:" + ex.GetType().Name, now))
                        Console.WriteLine("lang: reload failed, keeping "
                            + "previous strings: " + ex.GetType().Name);
                }
            }
        }

        private Snapshot Current {
            get {
                this.ReloadIfChanged();
                return this.snapshot;
            }
        }

        private static Snapshot BuildSnapshot(string lang, string? botDir,
                out bool failed, Action<string>? reportError = null) {
            failed = false;
            var snapshot = new Snapshot();
            var strings = snapshot.Strings;
            var arrays = snapshot.Arrays;
            var numbers = snapshot.Numbers;
            var byLanguage = snapshot.ByLanguage;
            var arraysByLanguage = snapshot.ArraysByLanguage;
            // 相手言語で返す定型文のため、選択言語が日本語でも英語分は読む。
            // 既定表示 (strings) への上書きは ja → 選択言語の順だけ。
            // 配列 (コマンドキーワード・抽出パターン) と数値表 (都市名等) は
            // 見つかった全言語ファイル分を和集合にする。lang/fr.json を足す
            // だけで、その言語の発言からも誕生日等を拾えるようにするため。
            // 列挙失敗も「失敗」として扱い、再読み込み時は前の文面を保持する。
            bool anyFailed = false;
            void TrackError(string message) {
                anyFailed = true;
                Report(reportError, message);
            }
            foreach (string code in DiscoverCodes(lang, botDir, TrackError)) {
                var own = new Dictionary<string, string>();
                var ownArrays = new Dictionary<string, List<string>>();
                var ownNumbers = new List<(string Key, int Value)>();
                // 弱い順に上書き: 同梱 → BOTフォルダ
                foreach (string? path in CandidatePaths(code, botDir, TrackError)) {
                    if (path == null) continue;
                    if (!Merge(path, own, ownArrays, ownNumbers, TrackError))
                        anyFailed = true;
                }
                foreach (var (key, value) in ownNumbers) {
                    int at = numbers.FindIndex(n => n.Key == key);
                    if (at >= 0) numbers[at] = (key, value);
                    else numbers.Add((key, value));
                }
                byLanguage[code] = own;
                arraysByLanguage[code] = ownArrays;
                if (code == "ja" || code == lang) {
                    foreach (var kv in own) strings[kv.Key] = kv.Value;
                }
                // キーワードは全言語の和集合 (英語話者にも日本語BOTで効く)
                foreach (var kv in ownArrays) {
                    if (!arrays.TryGetValue(kv.Key, out var list)) {
                        list = new List<string>();
                        arrays[kv.Key] = list;
                    }
                    foreach (string v in kv.Value) {
                        if (!list.Contains(v)) list.Add(v);
                    }
                }
            }
            failed = anyFailed;
            return snapshot;
        }

        // ja → en → 選択言語 → 見つかったその他の言語ファイル (名前順)。
        private static List<string> DiscoverCodes(string lang, string? botDir,
                Action<string>? reportError = null) {
            var codes = new List<string> { "ja", "en", lang };
            var found = new SortedSet<string>();
            foreach (string dir in LangDirs(botDir)) {
                try {
                    if (!Directory.Exists(dir)) continue;
                    // 大文字ファイル名 (JA.JSON 等) も拾うため拡張子は
                    // 大小文字不問で見る ("*.json" はLinuxで大文字を拾わない)。
                    foreach (string file in Directory.GetFiles(dir)) {
                        if (!file.EndsWith(".json",
                                StringComparison.OrdinalIgnoreCase)) continue;
                        string code = Path.GetFileNameWithoutExtension(file)
                            .ToLowerInvariant();
                        if (Regex.IsMatch(code, @"^[a-z]{2,10}(-[a-z]{2,10})?$"))
                            found.Add(code);
                    }
                } catch (Exception ex) {
                    Report(reportError, "lang: failed to list lang dir: "
                        + ex.GetType().Name);
                }
            }
            foreach (string code in found) {
                if (!codes.Contains(code)) codes.Add(code);
            }
            return codes;
        }

        private static void Report(Action<string>? reportError, string message) {
            if (reportError != null) reportError(message);
            else Console.WriteLine(message);
        }

        // カレント取得等の例外で全体を落とさない。取れなければその候補を外す。
        private static string? SafeCurrentDirectory() {
            try {
                return Directory.GetCurrentDirectory();
            } catch {
                return null;
            }
        }

        private static List<string> LangDirs(string? botDir) {
            var dirs = new List<string>();
            try {
                dirs.Add(Path.Combine(AppContext.BaseDirectory, "lang"));
            } catch {
                // 実行ファイル位置が取れなければ同梱候補なしで続行
            }
            string? current = SafeCurrentDirectory();
            if (current != null) dirs.Add(Path.Combine(current, "lang"));
            if (!string.IsNullOrEmpty(botDir))
                dirs.Add(Path.Combine(botDir, "lang"));
            return dirs;
        }

        private static IEnumerable<string?> CandidatePaths(string code,
                string? botDir, Action<string>? reportError = null) {
            foreach (string dir in LangDirs(botDir))
                yield return ResolveCandidate(dir, code, reportError);
        }

        // <dir>/<code>.json。大文字ファイル名 (JA.json 等) しか無い場合も
        // 読めるよう、正確な名前が無ければ大小文字不問で探す。
        private static string ResolveCandidate(string dir, string code,
                Action<string>? reportError) {
            string exact = Path.Combine(dir, code + ".json");
            try {
                if (File.Exists(exact) || !Directory.Exists(dir)) return exact;
                foreach (string file in Directory.GetFiles(dir)) {
                    if (Path.GetFileName(file).Equals(code + ".json",
                            StringComparison.OrdinalIgnoreCase))
                        return file;
                }
            } catch (Exception ex) {
                Report(reportError, "lang: failed to list lang dir: "
                    + ex.GetType().Name);
            }
            return exact;
        }

        // テスト用: JSON文字列から直接作る (後勝ちでマージ)。
        internal static Lang FromJson(string language, params string[] jsonTexts) {
            var strings = new Dictionary<string, string>();
            var arrays = new Dictionary<string, List<string>>();
            var numbers = new List<(string Key, int Value)>();
            var byLanguage = new Dictionary<string, Dictionary<string, string>>();
            var arraysByLanguage = new Dictionary<string, Dictionary<string, List<string>>>();
            string lang = Normalize(language);
            // 1つ目を日本語、2つ目以降を選択言語として扱う (テスト用)。
            for (int i = 0; i < jsonTexts.Length; i++) {
                string code = i == 0 ? "ja" : lang;
                if (!byLanguage.TryGetValue(code, out var own)) {
                    own = new Dictionary<string, string>();
                    byLanguage[code] = own;
                }
                if (!arraysByLanguage.TryGetValue(code, out var ownArrays)) {
                    ownArrays = new Dictionary<string, List<string>>();
                    arraysByLanguage[code] = ownArrays;
                }
                MergeText(jsonTexts[i], own, ownArrays, numbers);
                foreach (var kv in own) strings[kv.Key] = kv.Value;
                foreach (var kv in ownArrays) {
                    if (!arrays.TryGetValue(kv.Key, out var list)) {
                        list = new List<string>();
                        arrays[kv.Key] = list;
                    }
                    foreach (string v in kv.Value) {
                        if (!list.Contains(v)) list.Add(v);
                    }
                }
            }
            return new Lang(lang, new Snapshot {
                Strings = strings, Arrays = arrays, Numbers = numbers,
                ByLanguage = byLanguage, ArraysByLanguage = arraysByLanguage,
            });
        }

        private static bool Merge(string path, Dictionary<string, string> strings,
                Dictionary<string, List<string>> arrays,
                List<(string Key, int Value)> numbers,
                Action<string>? reportError = null) {
            try {
                if (!File.Exists(path)) return true;
                MergeText(File.ReadAllText(path), strings, arrays, numbers);
                return true;
            } catch (Exception ex) {
                // 壊れた言語ファイルで起動を止めない。日本語フォールバックで続行。
                // 再読み込み時は呼び出し側が前の文面を保持する (issue #200)。
                Report(reportError, "lang: failed to read "
                    + Path.GetFileName(path) + ": " + ex.GetType().Name);
                return false;
            }
        }

        // 形式: { "key": "文字列", "commands": { "exitCommand": ["終了", "exit"] } }
        // 入れ子オブジェクトは "commands.exitCommand" のようなドット区切りキーになる。
        private static void MergeText(string json, Dictionary<string, string> strings,
                Dictionary<string, List<string>> arrays,
                List<(string Key, int Value)> numbers) {
            using var doc = JsonDocument.Parse(json);
            void Walk(JsonElement el, string prefix) {
                foreach (var prop in el.EnumerateObject()) {
                    if (prop.Name.StartsWith("_")) continue; // コメント用キー
                    string key = prefix.Length == 0 ? prop.Name : prefix + "." + prop.Name;
                    switch (prop.Value.ValueKind) {
                        case JsonValueKind.String:
                            strings[key] = prop.Value.GetString() ?? "";
                            break;
                        case JsonValueKind.Array:
                            // 配列 (コマンドキーワード) は上書きでなく和集合。
                            // 英語設定でも日本語コマンドが効くようにする。
                            if (!arrays.TryGetValue(key, out var list)) {
                                list = new List<string>();
                                arrays[key] = list;
                            }
                            foreach (var v in prop.Value.EnumerateArray()) {
                                if (v.ValueKind != JsonValueKind.String) continue;
                                string s = v.GetString() ?? "";
                                if (s.Length > 0 && !list.Contains(s)) list.Add(s);
                            }
                            break;
                        case JsonValueKind.Number:
                            // 数値表 (extract.cities 等)。同じキーは後勝ちで
                            // 出現位置は保つ。
                            if (prop.Value.TryGetInt32(out int number)) {
                                int at = numbers.FindIndex(n => n.Key == key);
                                if (at >= 0) numbers[at] = (key, number);
                                else numbers.Add((key, number));
                            }
                            break;
                        case JsonValueKind.Object:
                            Walk(prop.Value, key);
                            break;
                    }
                }
            }
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("lang file root is not an object");
            Walk(doc.RootElement, "");
        }

        // キーが無ければキー自体を返す (欠けが目に見える形)。
        public string Get(string key) =>
            this.Current.Strings.TryGetValue(key, out string? value) ? value : key;

        // 指定言語の文面。無ければ選択言語→日本語→キー自体の順に落とす。
        // 相手の発言言語に合わせて返したい定型文用。
        public string GetFor(string? language, string key) {
            string code = Normalize(language);
            if (this.Current.ByLanguage.TryGetValue(code, out var own)
                && own.TryGetValue(key, out string? value)) return value;
            return this.Get(key);
        }

        public string FormatFor(string? language, string key, params object[] args) {
            string template = this.GetFor(language, key);
            try {
                return string.Format(template, args);
            } catch (FormatException) {
                return template;
            }
        }

        public string Format(string key, params object[] args) {
            string template = this.Get(key);
            try {
                return string.Format(template, args);
            } catch (FormatException) {
                return template;
            }
        }

        // コマンド判定キーワード。日本語分と選択言語分はマージ済みなので、
        // 英語設定でも日本語コマンドは効く (逆も同様)。
        public List<string> Keywords(string commandName) =>
            this.Patterns("commands." + commandName);

        // 配列キー (抽出パターン等)。全言語ファイル分の和集合、出現順。
        public List<string> Patterns(string key) =>
            this.Current.Arrays.TryGetValue(key, out var list)
                ? new List<string>(list) : new List<string>();

        // 指定言語の配列 (話題プール等、言語別に選びたいもの)。
        // 無ければ日本語 → 選択言語の順に落とす。和集合にはしない
        // (言語が混ざったプールから選ばないため)。
        public List<string> PatternsFor(string? language, string key) {
            foreach (string code in new[] { Normalize(language), "ja", this.Language }) {
                if (this.Current.ArraysByLanguage.TryGetValue(code, out var own)
                        && own.TryGetValue(key, out var list) && list.Count > 0) {
                    return new List<string>(list);
                }
            }
            return new List<string>();
        }

        // 全言語分の配列を (言語コード, 値) の一覧で返す。
        // 伝言パターンのように、当たったパターンの言語で返答したいもの用。
        public List<(string Language, string Pattern)> PatternsWithLanguage(string key) {
            var result = new List<(string, string)>();
            foreach (var (code, own) in this.Current.ArraysByLanguage) {
                if (!own.TryGetValue(key, out var list)) continue;
                foreach (string pattern in list) {
                    if (!result.Contains((code, pattern))) result.Add((code, pattern));
                }
            }
            return result;
        }

        // 数値表。"extract.cities" のような接頭辞で引き、末尾の名前と値の
        // 一覧を出現順に返す (都市名→オフセット分など)。
        public List<(string Name, int Value)> Numbers(string prefix) {
            string head = prefix + ".";
            var result = new List<(string, int)>();
            foreach (var (key, value) in this.Current.Numbers) {
                if (key.StartsWith(head)) result.Add((key.Substring(head.Length), value));
            }
            return result;
        }

        // 抽出パターン (言語ファイルの正規表現) の照合。壊れたパターンや
        // 時間のかかるパターンで会話を止めないよう、失敗は不一致として扱う。
        private static readonly HashSet<string> badPatterns = new();
        private static readonly object badPatternsGate = new();

        internal static Match? MatchPattern(string text, string pattern,
                RegexOptions options = RegexOptions.IgnoreCase) {
            try {
                var match = Regex.Match(text, pattern,
                    options, TimeSpan.FromMilliseconds(250));
                return match.Success ? match : null;
            } catch (Exception ex) {
                // 壊れたパターンで発言のたびにログを連打しない。
                // パターン文字列自体も出さない (issue #195)。
                lock (badPatternsGate) {
                    if (badPatterns.Add(pattern))
                        Console.WriteLine("lang: bad extract pattern: "
                            + ex.GetType().Name);
                }
                return null;
            }
        }

        internal static bool MatchesAny(string text, IEnumerable<string> patterns) {
            foreach (string pattern in patterns) {
                if (MatchPattern(text, pattern) != null) return true;
            }
            return false;
        }
    }
}
