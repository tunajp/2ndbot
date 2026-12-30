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
        private readonly Dictionary<string, string> strings;
        private readonly Dictionary<string, List<string>> arrays;
        // 数値表 (都市名→UTCオフセット分、時間帯の語→代表時刻、月名→月番号)。
        // 全言語ファイル分を出現順に保持する (抽出は先に書かれた方を優先)。
        private readonly List<(string Key, int Value)> numbers;
        // 言語ごとの文字列。相手の発言言語で返したい定型文
        // (記憶消去の返答等) を GetFor で引くために持つ。
        private readonly Dictionary<string, Dictionary<string, string>> byLanguage;
        // 言語ごとの配列。話題プールのように言語別に選びたいものと、
        // 伝言パターンのように「どの言語のパターンに当たったか」で
        // 返答言語を決めたいもののために持つ。
        private readonly Dictionary<string, Dictionary<string, List<string>>> arraysByLanguage;

        private Lang(string language, Dictionary<string, string> strings,
                Dictionary<string, List<string>> arrays,
                Dictionary<string, Dictionary<string, string>>? byLanguage = null,
                List<(string Key, int Value)>? numbers = null,
                Dictionary<string, Dictionary<string, List<string>>>? arraysByLanguage = null) {
            this.Language = language;
            this.strings = strings;
            this.arrays = arrays;
            this.byLanguage = byLanguage ?? new();
            this.numbers = numbers ?? new();
            this.arraysByLanguage = arraysByLanguage ?? new();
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
        public static Lang Load(string? language, string? botDir) {
            string lang = Normalize(language);
            var strings = new Dictionary<string, string>();
            var arrays = new Dictionary<string, List<string>>();
            var numbers = new List<(string Key, int Value)>();
            var byLanguage = new Dictionary<string, Dictionary<string, string>>();
            var arraysByLanguage = new Dictionary<string, Dictionary<string, List<string>>>();
            // 相手言語で返す定型文のため、選択言語が日本語でも英語分は読む。
            // 既定表示 (strings) への上書きは ja → 選択言語の順だけ。
            // 配列 (コマンドキーワード・抽出パターン) と数値表 (都市名等) は
            // 見つかった全言語ファイル分を和集合にする。lang/fr.json を足す
            // だけで、その言語の発言からも誕生日等を拾えるようにするため。
            foreach (string code in DiscoverCodes(lang, botDir)) {
                var own = new Dictionary<string, string>();
                var ownArrays = new Dictionary<string, List<string>>();
                var ownNumbers = new List<(string Key, int Value)>();
                // 弱い順に上書き: 同梱 → BOTフォルダ
                foreach (string? path in CandidatePaths(code, botDir)) {
                    if (path == null) continue;
                    Merge(path, own, ownArrays, ownNumbers);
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
            return new Lang(lang, strings, arrays, byLanguage, numbers, arraysByLanguage);
        }

        // ja → en → 選択言語 → 見つかったその他の言語ファイル (名前順)。
        private static List<string> DiscoverCodes(string lang, string? botDir) {
            var codes = new List<string> { "ja", "en", lang };
            var dirs = new List<string> {
                Path.Combine(AppContext.BaseDirectory, "lang"),
                Path.Combine(Directory.GetCurrentDirectory(), "lang"),
            };
            if (!string.IsNullOrEmpty(botDir)) dirs.Add(Path.Combine(botDir, "lang"));
            var found = new SortedSet<string>();
            foreach (string dir in dirs) {
                try {
                    if (!Directory.Exists(dir)) continue;
                    foreach (string file in Directory.GetFiles(dir, "*.json")) {
                        string code = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
                        if (Regex.IsMatch(code, @"^[a-z]{2,10}(-[a-z]{2,10})?$")) found.Add(code);
                    }
                } catch (Exception ex) {
                    Console.WriteLine("lang: failed to list lang dir: "
                        + ex.GetType().Name);
                }
            }
            foreach (string code in found) {
                if (!codes.Contains(code)) codes.Add(code);
            }
            return codes;
        }

        private static IEnumerable<string?> CandidatePaths(string code, string? botDir) {
            yield return Path.Combine(AppContext.BaseDirectory, "lang", code + ".json");
            yield return Path.Combine(Directory.GetCurrentDirectory(), "lang", code + ".json");
            if (!string.IsNullOrEmpty(botDir)) {
                yield return Path.Combine(botDir, "lang", code + ".json");
            }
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
            return new Lang(lang, strings, arrays, byLanguage, numbers, arraysByLanguage);
        }

        private static void Merge(string path, Dictionary<string, string> strings,
                Dictionary<string, List<string>> arrays,
                List<(string Key, int Value)> numbers) {
            try {
                if (!File.Exists(path)) return;
                MergeText(File.ReadAllText(path), strings, arrays, numbers);
            } catch (Exception ex) {
                // 壊れた言語ファイルで起動を止めない。日本語フォールバックで続行。
                Console.WriteLine("lang: failed to read "
                    + Path.GetFileName(path) + ": " + ex.GetType().Name);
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
            if (doc.RootElement.ValueKind == JsonValueKind.Object) {
                Walk(doc.RootElement, "");
            }
        }

        // キーが無ければキー自体を返す (欠けが目に見える形)。
        public string Get(string key) =>
            this.strings.TryGetValue(key, out string? value) ? value : key;

        // 指定言語の文面。無ければ選択言語→日本語→キー自体の順に落とす。
        // 相手の発言言語に合わせて返したい定型文用。
        public string GetFor(string? language, string key) {
            string code = Normalize(language);
            if (this.byLanguage.TryGetValue(code, out var own)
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
            this.arrays.TryGetValue(key, out var list)
                ? new List<string>(list) : new List<string>();

        // 指定言語の配列 (話題プール等、言語別に選びたいもの)。
        // 無ければ日本語 → 選択言語の順に落とす。和集合にはしない
        // (言語が混ざったプールから選ばないため)。
        public List<string> PatternsFor(string? language, string key) {
            foreach (string code in new[] { Normalize(language), "ja", this.Language }) {
                if (this.arraysByLanguage.TryGetValue(code, out var own)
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
            foreach (var (code, own) in this.arraysByLanguage) {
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
            foreach (var (key, value) in this.numbers) {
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
