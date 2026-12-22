using System.Text.Json;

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
        // 言語ごとの文字列。相手の発言言語で返したい定型文
        // (記憶消去の返答等) を GetFor で引くために持つ。
        private readonly Dictionary<string, Dictionary<string, string>> byLanguage;

        private Lang(string language, Dictionary<string, string> strings,
                Dictionary<string, List<string>> arrays,
                Dictionary<string, Dictionary<string, string>>? byLanguage = null) {
            this.Language = language;
            this.strings = strings;
            this.arrays = arrays;
            this.byLanguage = byLanguage ?? new();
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
            var byLanguage = new Dictionary<string, Dictionary<string, string>>();
            // 相手言語で返す定型文のため、選択言語が日本語でも英語分は読む。
            // 既定表示 (strings) への上書きは ja → 選択言語の順だけ。
            foreach (string code in new[] { "ja", "en", lang }.Distinct()) {
                var own = new Dictionary<string, string>();
                var ownArrays = new Dictionary<string, List<string>>();
                // 弱い順に上書き: 同梱 → BOTフォルダ
                foreach (string? path in CandidatePaths(code, botDir)) {
                    if (path == null) continue;
                    Merge(path, own, ownArrays);
                }
                byLanguage[code] = own;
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
            return new Lang(lang, strings, arrays, byLanguage);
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
            var byLanguage = new Dictionary<string, Dictionary<string, string>>();
            string lang = Normalize(language);
            // 1つ目を日本語、2つ目以降を選択言語として扱う (テスト用)。
            for (int i = 0; i < jsonTexts.Length; i++) {
                string code = i == 0 ? "ja" : lang;
                if (!byLanguage.TryGetValue(code, out var own)) {
                    own = new Dictionary<string, string>();
                    byLanguage[code] = own;
                }
                MergeText(jsonTexts[i], own, arrays);
                foreach (var kv in own) strings[kv.Key] = kv.Value;
            }
            return new Lang(lang, strings, arrays, byLanguage);
        }

        private static void Merge(string path, Dictionary<string, string> strings,
                Dictionary<string, List<string>> arrays) {
            try {
                if (!File.Exists(path)) return;
                MergeText(File.ReadAllText(path), strings, arrays);
            } catch (Exception ex) {
                // 壊れた言語ファイルで起動を止めない。日本語フォールバックで続行。
                Console.WriteLine("lang: failed to read " + path + ": " + ex.Message);
            }
        }

        // 形式: { "key": "文字列", "commands": { "exitCommand": ["終了", "exit"] } }
        // 入れ子オブジェクトは "commands.exitCommand" のようなドット区切りキーになる。
        private static void MergeText(string json, Dictionary<string, string> strings,
                Dictionary<string, List<string>> arrays) {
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
            this.arrays.TryGetValue("commands." + commandName, out var list)
                ? new List<string>(list) : new List<string>();
    }
}
