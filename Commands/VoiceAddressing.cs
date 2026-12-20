using NMeCab.Specialized;

namespace _2ndbot.Commands {
    internal static class VoiceAddressing {
        private static readonly string[] Honorifics = { "ちゃん", "くん", "さん", "君", "様" };

        internal static bool IsAddressed(string text, IEnumerable<string> nicknames,
            MeCabIpaDicTagger tagger, CancellationToken token) {
            lock (tagger) {
                token.ThrowIfCancellationRequested();
                var candidates = tagger.Parse(text)
                    .Where(node => node.PartsOfSpeech == "名詞" &&
                        node.PartsOfSpeechSection1 == "固有名詞" && node.PartsOfSpeechSection2 == "人名")
                    .ToArray();
                foreach (string nickname in nicknames) {
                    token.ThrowIfCancellationRequested();
                    string name = nickname.Trim();
                    foreach (string suffix in Honorifics) {
                        if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && name.Length > suffix.Length) {
                            name = name[..^suffix.Length];
                            break;
                        }
                    }
                    if (name.Length < 2) continue;
                    var nameNodes = tagger.Parse(name).ToArray();
                    if (nameNodes.Length != 1 || string.IsNullOrEmpty(nameNodes[0].Reading) ||
                        nameNodes[0].Reading == "*") continue;
                    string reading = nameNodes[0].Reading;
                    foreach (var candidate in candidates) {
                        string surface = candidate.Surface;
                        if (surface.Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
                        if (surface.Length == name.Length && surface.Length >= 2 &&
                            surface[0] == name[0] && DistanceAtMost(surface, name, 1)) return true;
                        string? candidateReading = candidate.Reading;
                        if (reading.Length >= 4 && candidateReading != null && candidateReading.Length >= 4 &&
                            reading.AsSpan(0, 2).SequenceEqual(candidateReading.AsSpan(0, 2)) &&
                            DistanceAtMost(reading, candidateReading, 2)) return true;
                    }
                }
                return false;
            }
        }

        private static bool DistanceAtMost(string first, string second, int maximum) {
            if (Math.Abs(first.Length - second.Length) > maximum) return false;
            var previous = Enumerable.Range(0, second.Length + 1).ToArray();
            var current = new int[second.Length + 1];
            for (int i = 1; i <= first.Length; i++) {
                current[0] = i;
                for (int j = 1; j <= second.Length; j++) {
                    current[j] = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1),
                        previous[j - 1] + (first[i - 1] == second[j - 1] ? 0 : 1));
                }
                (previous, current) = (current, previous);
            }
            return previous[second.Length] <= maximum;
        }
    }
}
