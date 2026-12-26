using System.Text.RegularExpressions;
using LibreMetaverse;

namespace SecondBot.Client {
    internal enum ConfirmationResult { None, Pending, Confirmed, Cancelled, Expired }

    internal sealed record PreparedL2Intent(IntentL2Request Request, string Summary, UUID Target,
        string? EnglishSummary = null);
    internal sealed record PendingIntent(string Kind, DateTimeOffset ExpiresAt,
        PreparedL2Intent? Prepared = null, int Channel = 0, bool Addressed = true, string Source = "tag",
        bool Ready = true);

    internal sealed class IntentConfirmation {
        private static readonly Regex Affirmative = new(
            @"^(?:はい|うん|お願いします|実行して|yes|yep|confirm|please do)[。.!！]?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Negative = new(
            @"^(?:いいえ|いや|やめて|キャンセル|取り消し|no|nope|cancel|never mind)[。.!！]?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private readonly Dictionary<string, PendingIntent> pending = new();
        private readonly Dictionary<string, long> revisions = new();
        private readonly object gate = new();
        private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(90);

        internal long Revision(string person) {
            lock (this.gate) return this.revisions.GetValueOrDefault(person);
        }

        internal bool SetIfCurrent(string person, PreparedL2Intent prepared, int channel, bool addressed,
                string source, long revision, DateTimeOffset now) {
            lock (this.gate) {
                if (this.revisions.GetValueOrDefault(person) != revision) return false;
                this.pending[person] = new PendingIntent(prepared.Request.Kind, now + Lifetime,
                    prepared, channel, addressed, source, Ready: false);
                return true;
            }
        }

        internal bool ArmIfCurrent(string person, PreparedL2Intent prepared, long revision) {
            lock (this.gate) {
                if (this.revisions.GetValueOrDefault(person) != revision
                        || !this.pending.TryGetValue(person, out var intent)
                        || !ReferenceEquals(intent.Prepared, prepared)) return false;
                this.pending[person] = intent with { Ready = true };
                return true;
            }
        }

        internal (ConfirmationResult Result, PendingIntent? Intent) Incoming(
                string person, string text, int channel, DateTimeOffset now, bool onlyIfPending,
                out long revision) {
            lock (this.gate) {
                this.pending.TryGetValue(person, out var intent);
                revision = this.revisions.GetValueOrDefault(person);
                if (onlyIfPending && (intent == null || intent.Channel != channel))
                    return (ConfirmationResult.None, null);
                this.revisions[person] = ++revision;
                if (intent == null) return (ConfirmationResult.None, null);
                if (now >= intent.ExpiresAt) {
                    this.pending.Remove(person);
                    return (ConfirmationResult.Expired, intent);
                }
                if (intent.Channel != channel) {
                    this.pending.Remove(person);
                    return (ConfirmationResult.Cancelled, intent);
                }
                string response = (text ?? "").Trim();
                this.pending.Remove(person);
                if (!intent.Ready) return (ConfirmationResult.Pending, intent);
                if (Affirmative.IsMatch(response)) return (ConfirmationResult.Confirmed, intent);
                if (Negative.IsMatch(response)) return (ConfirmationResult.Cancelled, intent);
                return (ConfirmationResult.Pending, intent);
            }
        }

        internal static bool IsResponse(string text) {
            string value = (text ?? "").Trim();
            return Affirmative.IsMatch(value) || Negative.IsMatch(value);
        }

    }
}
