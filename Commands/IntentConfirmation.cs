using System.Text.RegularExpressions;

namespace SecondBot.Client {
    internal enum ConfirmationResult { None, Pending, Confirmed, Cancelled, Expired }

    internal sealed record PendingIntent(string Kind, DateTimeOffset ExpiresAt);

    internal sealed class IntentConfirmation {
        private static readonly Regex Affirmative = new(
            @"^(?:はい|うん|お願いします|実行して|yes|yep|confirm|please do)[。.!！]?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Negative = new(
            @"^(?:いいえ|いや|やめて|キャンセル|取り消し|no|nope|cancel|never mind)[。.!！]?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private readonly Dictionary<string, PendingIntent> pending = new();
        private readonly object gate = new();
        private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(90);

        internal void Set(string person, string kind, DateTimeOffset now) {
            ArgumentException.ThrowIfNullOrWhiteSpace(person);
            ArgumentException.ThrowIfNullOrWhiteSpace(kind);
            lock (this.gate) this.pending[person] = new PendingIntent(kind, now + Lifetime);
        }

        internal (ConfirmationResult Result, PendingIntent? Intent) Respond(
                string person, string text, DateTimeOffset now) {
            lock (this.gate) {
                if (!this.pending.TryGetValue(person, out var intent))
                    return (ConfirmationResult.None, null);
                if (now >= intent.ExpiresAt) {
                    this.pending.Remove(person);
                    return (ConfirmationResult.Expired, intent);
                }
                string response = (text ?? "").Trim();
                if (Affirmative.IsMatch(response)) {
                    this.pending.Remove(person);
                    return (ConfirmationResult.Confirmed, intent);
                }
                if (Negative.IsMatch(response)) {
                    this.pending.Remove(person);
                    return (ConfirmationResult.Cancelled, intent);
                }
                return (ConfirmationResult.Pending, null);
            }
        }
    }
}
