using System.Globalization;
using LibreMetaverse;

namespace SecondBot.Client {
    internal sealed record LegacyCommandMatch(string Command, string Keyword, string Text, string Arguments);

    internal static class LegacyCommandMatcher {
        internal static LegacyCommandMatch? Match(string message, IEnumerable<string> names,
                IEnumerable<KeyValuePair<string, List<string>>> commands) {
            string text = message.Trim();
            foreach (string name in names.Where(n => !string.IsNullOrWhiteSpace(n)).OrderByDescending(n => n.Length)) {
                if (!text.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;
                text = text.Substring(name.Length).TrimStart(' ', '　', ',', '、', ':', '：');
                break;
            }
            LegacyCommandMatch? best = null;
            foreach (var command in commands) {
                var definition = IntentCatalog.Find(command.Key);
                if (definition == null) continue;
                foreach (string keyword in command.Value) {
                    if (keyword.Length == 0 || !text.StartsWith(keyword, StringComparison.OrdinalIgnoreCase)) continue;
                    if (text.Length > keyword.Length && char.IsAsciiLetterOrDigit(keyword[^1])
                            && char.IsAsciiLetterOrDigit(text[keyword.Length])) continue;
                    string args = text.Substring(keyword.Length).Trim();
                    if (command.Key == "chatModeCommand" && args.Length == 0) {
                        if (keyword.EndsWith(" all", StringComparison.OrdinalIgnoreCase)) args = "all";
                        else if (keyword.EndsWith(" nominate", StringComparison.OrdinalIgnoreCase)) args = "nominate";
                    }
                    if (definition.Tier <= IntentTier.L1 && command.Key != "galmojiCommand"
                            && command.Key != "galmojiConvCommand"
                            && args.Trim(' ', '。', '、', '.', '!', '！', '?', '？').Length != 0) continue;
                    if (best == null || keyword.Length > best.Keyword.Length)
                        best = new LegacyCommandMatch(command.Key, keyword, text, args);
                }
            }
            return best;
        }

        internal static bool ValidArguments(LegacyCommandMatch match) {
            string[] args = match.Arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            switch (match.Command) {
                case "teleportCommand":
                    if (args.Length != 1) return false;
                    string[] parts = args[0].Split('/');
                    return parts.Length == 4 && parts[0].Length > 0
                        && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                        && float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float y)
                        && float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float z)
                        && float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z)
                        && x >= 0 && x < 256 && y >= 0 && y < 256 && z >= 0 && z <= 4096;
                case "channelChatCommand":
                    return args.Length >= 2 && int.TryParse(args[0], out _);
                case "buttonClickCommand":
                    return args.Length == 4 && int.TryParse(args[0], out _)
                        && int.TryParse(args[1], out int index) && index >= 0
                        && args[2].Length > 0 && UUID.TryParse(args[3], out _);
                case "sitCommand":
                case "touchCommand":
                    return args.Length == 1 && UUID.TryParse(args[0], out _);
                case "groupCommand":
                case "attachCommand":
                case "detachCommand":
                    return args.Length == 1 && match.Text.Length > match.Keyword.Length
                        && char.IsWhiteSpace(match.Text[match.Keyword.Length]);
                case "randomCommand":
                case "galmojiCommand":
                    return args.Length == 1 && (args[0].Equals("on", StringComparison.OrdinalIgnoreCase)
                        || args[0].Equals("off", StringComparison.OrdinalIgnoreCase));
                case "chatModeCommand":
                    return args.Length == 1 && (args[0] == "指名" || args[0] == "全レス"
                        || args[0].Equals("nominate", StringComparison.OrdinalIgnoreCase)
                        || args[0].Equals("all", StringComparison.OrdinalIgnoreCase));
                case "appearanceCommand":
                case "shootCommand":
                case "exitCommand":
                case "patrolPauseCommand":
                case "patrolResumeCommand":
                case "followCommand":
                case "gotoHomeCommand":
                case "inventoryCommand":
                case "itemListCommand":
                case "debugCommand":
                    return match.Arguments.Trim(' ', '。', '.', '!', '！').Length == 0;
                default:
                    return true;
            }
        }
    }
}
