using System.Text.RegularExpressions;

namespace SecondBot.Client {
    // 伝言板・共有メモ・ブラックリストの明示コマンド判定。
    //
    // 判定パターンは言語ファイル (lang/*.json の board セクション) に置き、
    // 全言語分を和集合で照合する。宛先は (?<name>...)、本文は (?<body>...)
    // の名前付きグループで切り出す。
    //
    // セキュリティの前提 (子分Geminiレビュー採用):
    // - パターンは行頭アンカー ^ 必須。無いものは無効化してログに残す
    //   (文中の偶然の一致で伝言・ブラックリスト操作を発動させない)
    // - 必須グループ (name / body) が無いパターンは無効化してログに残す
    // - 名前と本文の区切りはパターン側で厳格に書く (英語は「tell X: 本文」
    //   のコロン必須など)。宛先名に区切り文字が混ざったものは弾く
    // - 壊れた・遅い正規表現は不一致扱い (Lang.MatchPattern の250ms方式)
    // - 権限判定はここではしない。UUIDでの判定は SharedMemoryStore 側のまま
    internal static class SharedCommandParser {
        internal enum Kind {
            None,
            BlacklistShow,
            BlacklistAdd,
            BlacklistRemove,
            NoteDelete,
            NoteAdd,
            Message,
            // 「○○によろしく言っといて」等の自然な言い方。宛先が仲いい人
            // リストにいる場合だけ扱い、そうでなければ通常会話に回す。
            NaturalMessage,
            NaturalBlacklistAdd,
            NaturalBlacklistRemove,
            NaturalNoteAdd,
        }

        internal readonly record struct Result(
            Kind Kind, string Name, string Body, string Language);

        // 宛先名として受け付ける最大長。アカウント名より十分長く、
        // 本文の誤切り出しを弾ける程度に絞る。
        internal const int MaxNameLength = 64;

        private static readonly (Kind Kind, string Key, bool NeedsName, bool NeedsBody)[] Specs = {
            (Kind.BlacklistShow, "board.blacklistShow", false, false),
            (Kind.BlacklistAdd, "board.blacklistAdd", true, false),
            (Kind.BlacklistRemove, "board.blacklistRemove", true, false),
            (Kind.NoteDelete, "board.noteDelete", false, false),
            (Kind.NoteAdd, "board.noteAdd", false, true),
            (Kind.Message, "board.message", true, true),
            (Kind.NaturalMessage, "board.naturalMessage", true, true),
            (Kind.NaturalBlacklistAdd, "board.naturalBlacklistAdd", true, false),
            (Kind.NaturalBlacklistRemove, "board.naturalBlacklistRemove", true, false),
            (Kind.NaturalNoteAdd, "board.naturalNoteAdd", false, true),
        };

        // 無効パターンのログは同じものについて1回だけ (会話のたびに流さない)。
        private static readonly HashSet<string> LoggedInvalid = new();
        private static readonly object LogGate = new();

        internal static Result Parse(string? text, Lang lang) {
            string input = (text ?? "").Trim();
            if (input.Length == 0 || lang == null) return new Result(Kind.None, "", "", "");
            foreach (var (kind, key, needsName, needsBody) in Specs) {
                foreach (var (language, pattern) in lang.PatternsWithLanguage(key)) {
                    if (!IsUsablePattern(key, pattern, needsName, needsBody)) continue;
                    Match? match = Lang.MatchPattern(input, pattern,
                        RegexOptions.IgnoreCase | RegexOptions.Singleline);
                    if (match == null) continue;
                    string name = needsName ? CleanName(match.Groups["name"].Value) : "";
                    string body = needsBody ? match.Groups["body"].Value.Trim() : "";
                    if (needsName && !IsPlausibleName(name)) continue;
                    if (needsBody && body.Length == 0) continue;
                    return new Result(kind, name, body, language);
                }
            }
            return new Result(Kind.None, "", "", "");
        }

        // 行頭アンカーと必須グループの有無を見る。欠けていれば無効化。
        internal static bool IsUsablePattern(string key, string pattern,
                bool needsName, bool needsBody) {
            string? problem = null;
            if (!pattern.StartsWith("^")) problem = "missing ^ anchor";
            else if (needsName && !pattern.Contains("(?<name>")) problem = "missing (?<name>...) group";
            else if (needsBody && !pattern.Contains("(?<body>")) problem = "missing (?<body>...) group";
            if (problem == null) return true;
            lock (LogGate) {
                if (LoggedInvalid.Add(key + "\n" + pattern)) {
                    Console.WriteLine("board: disabled pattern " + key
                        + " (" + problem + "): " + pattern);
                }
            }
            return false;
        }

        // 宛先名の整形。文末の句読点と前後の空白を落とす。
        internal static string CleanName(string? name) =>
            (name ?? "").Trim().TrimEnd('.', '!', '?', '。', '！', '？', '、', ',').Trim();

        // 宛先名として妥当か。区切り文字・改行・長すぎるものは
        // 切り出しの失敗として弾く (曖昧な宛先解決へ進ませない)。
        internal static bool IsPlausibleName(string name) {
            if (name.Length == 0 || name.Length > MaxNameLength) return false;
            foreach (char c in name) {
                if (c == ':' || c == '：' || c == '\n' || c == '\r') return false;
            }
            return true;
        }
    }
}
