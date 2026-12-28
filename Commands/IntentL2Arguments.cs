using System.Globalization;
using System.Text.RegularExpressions;
using LibreMetaverse;

namespace SecondBot.Client {
    internal sealed record IntentL2Request(string Kind, string Argument);

    internal static class IntentL2Arguments {
        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(100);
        private const string Name = @"(?<value>[\p{L}\p{M}\p{N}_ '&+.\-]{1,63}?)";
        private const string Location = @"(?<value>[\p{L}\p{M}\p{N}_ '&+.\-]{1,63}/[0-9]+(?:\.[0-9]+)?/[0-9]+(?:\.[0-9]+)?/[0-9]+(?:\.[0-9]+)?)";
        private const string ObjectId = @"(?<value>[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})";

        internal static IntentL2Request? Parse(string kind, string message, IEnumerable<string> botNames) {
            string text = (message ?? "").Trim();
            if (text.Length == 0 || text.Length > 256 || text.Contains('\n') || text.Contains('\r')
                    || text.Contains("[[") || text.Contains("]]")) return null;
            foreach (string name in botNames.Where(n => !string.IsNullOrWhiteSpace(n)).OrderByDescending(n => n.Length)) {
                if (!text.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
                if (text.Length > name.Length && char.IsAsciiLetterOrDigit(name[^1])
                        && char.IsAsciiLetterOrDigit(text[name.Length])) continue;
                text = text.Substring(name.Length).TrimStart(' ', '　', ',', '、', ':', '：');
                break;
            }
            string? pattern = kind switch {
                // 話者への追従 (引数なし) と、第三者への追従
                // (名前の断片が引数。候補選択は ParameterCandidates)。
                "followCommand" => @"(?:私に|わたしに)?(?:ついてきて|付いてきて|追従して)(?:ね)?|(?:please )?(?:follow me|come with me)(?: please)?"
                    + @"|" + Name + @"(?:さん|ちゃん|くん|君)?(?:に|へ)(?:ついて行って|付いて行って|追いかけて|追従して)(?:ね)?"
                    + @"|(?:please )?follow " + Name + @"(?: please)?",
                "gotoHomeCommand" => @"(?:お家|家|ホーム)に帰って(?:ね)?|(?:please )?(?:go home|return home)(?: please)?",
                "teleportCommand" => Location + @"(?:に|へ)(?:テレポートして|行って)(?:ね)?|(?:please )?(?:teleport|go) to " + Location + @"(?: please)?"
                    // 既知場所名 (patrol.json の Askable な場所。候補選択は ParameterCandidates)。
                    + @"|" + Name + @"(?:へ|に)(?:テレポートして|行って)(?:ね)?|(?:please )?(?:teleport|go) to " + Name + @"(?: please)?",
                "groupCommand" => Name + @"(?:のグループに|にグループを)(?:変えて|変更して|切り替えて)(?:ね)?|グループを" + Name + @"に(?:変えて|変更して|切り替えて)(?:ね)?|(?:please )?(?:switch|change) (?:the |your )?group to " + Name + @"(?: please)?",
                "attachCommand" => Name + @"を(?:装着して|着けて|つけて)(?:ね)?|(?:please )?(?:attach|wear) " + Name + @"(?: please)?",
                "detachCommand" => Name + @"を(?:外して|はずして|取り外して)(?:ね)?|(?:please )?(?:detach|take off) " + Name + @"(?: please)?",
                "sitCommand" => ObjectId + @"(?:に|へ)座って(?:ね)?|(?:please )?sit on " + ObjectId + @"(?: please)?",
                "chatModeCommand" => @"(?:チャットモードを)?(?<value>全レス|指名)(?:モード)?に(?:して|変えて|切り替えて)(?:ね)?|(?:please )?(?:switch|change) (?:the )?chat mode to (?<value>all|nominate)(?: please)?",
                "randomCommand" => @"ランダム発言を?(?<value>オン|オフ|on|off)にして(?:ね)?|(?:please )?turn random (?:speech|chat) (?<value>on|off)(?: please)?",
                // L3 は引数なし。元発言全体が厳格パターンに一致するときだけ
                // 通す (否定・引用・仮定・他者への依頼は一致しない)。
                "exitCommand" => @"(?:今日はもう|今日は|もう)?(?:終了して|ログアウトして)(?:ね)?|(?:please )?(?:log out|exit|shut down)(?: for today)?(?: please)?",
                "patrolPauseCommand" => @"巡回を(?:止めて|停止して|やめて)(?:ね)?|(?:please )?(?:pause|stop) (?:your )?patrol(?: please)?",
                "patrolResumeCommand" => @"巡回を(?:再開して|始めて|戻して)(?:ね)?|(?:please )?resume (?:your )?patrol(?: please)?",
                _ => null
            };
            if (pattern == null) return null;
            Match match = Regex.Match(text, @"^(?:" + pattern + @")[。.!！]*$", Options, Timeout);
            if (!match.Success) return null;
            string argument = match.Groups["value"].Value.Trim();
            if (kind is "groupCommand" or "attachCommand" or "detachCommand" && argument.Length == 0) return null;
            if (kind == "teleportCommand" && argument.Length == 0) return null;
            // 座標形式らしい断片 (スラッシュ入り) は場所名として扱わない。
            if (kind == "teleportCommand" && argument.Contains('/')
                    && !ValidLocation(argument)) return null;
            if (kind == "sitCommand" && (!UUID.TryParse(argument, out var id) || id == UUID.Zero)) return null;
            // 「私について行って」等は話者への追従として扱う。
            if (kind == "followCommand" && argument is "私" or "わたし" or "ぼく" or "ボク"
                    || kind == "followCommand"
                    && (argument.Equals("me", StringComparison.OrdinalIgnoreCase)
                        || argument.Equals("myself", StringComparison.OrdinalIgnoreCase)))
                argument = "";
            if (kind == "randomCommand") argument = argument.Equals("on", StringComparison.OrdinalIgnoreCase) || argument == "オン" ? "on" : "off";
            if (kind == "chatModeCommand") argument = argument.Equals("all", StringComparison.OrdinalIgnoreCase) || argument == "全レス" ? "全レス" : "指名";
            return new IntentL2Request(kind, argument);
        }

        internal static bool ValidLocation(string value) {
            string[] parts = value.Split('/');
            return parts.Length == 4 && parts[0].Trim().Length > 0
                && float.TryParse(parts[1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out float x)
                && float.TryParse(parts[2], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out float y)
                && float.TryParse(parts[3], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out float z)
                && float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z)
                && x >= 0 && x < 256 && y >= 0 && y < 256 && z >= 0 && z <= 4096;
        }

        internal static UUID ResolveUnique(string name, IEnumerable<(string Name, UUID Id)> candidates) {
            if (string.IsNullOrWhiteSpace(name)) return UUID.Zero;
            UUID result = UUID.Zero;
            bool found = false;
            foreach (var candidate in candidates) {
                if (!string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                if (found || candidate.Id == UUID.Zero) return UUID.Zero;
                result = candidate.Id;
                found = true;
            }
            return result;
        }
    }
}
