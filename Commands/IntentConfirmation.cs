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

        // 回答チャンネルとして受け付けるか。公開チャット (0) 発の
        // 確認は詳細をIM (1) で送るため、同一UUIDからのIM回答も
        // 受ける (IMは公開より私的)。逆にIM発の確認への公開回答は
        // 受けない。権限再確認は呼び出し側が元チャンネルで行い、
        // IM回答で im-only 等の条件が緩まないようにする。
        internal static bool ChannelAcceptable(int pendingChannel,
                int answerChannel) =>
            pendingChannel == answerChannel
            || (pendingChannel == 0 && answerChannel == 1);

        internal (ConfirmationResult Result, PendingIntent? Intent) Incoming(
                string person, string text, int channel, DateTimeOffset now, bool onlyIfPending,
                out long revision) {
            lock (this.gate) {
                this.pending.TryGetValue(person, out var intent);
                revision = this.revisions.GetValueOrDefault(person);
                // 指名なし発言の照合では、関係ない発言や受け付けない
                // チャンネルの発言で保留を消さない (公開の相槌「はい」
                // でIM確認が消えない)。指名あり・IMの発言でチャンネル
                // 不一致の肯定/否定は下で取消として表面化し、呼び出し
                // 側が取消理由の定型文で消費する。
                if (onlyIfPending && (intent == null
                        || !ChannelAcceptable(intent.Channel, channel)))
                    return (ConfirmationResult.None, null);
                this.revisions[person] = ++revision;
                if (intent == null) return (ConfirmationResult.None, null);
                if (now >= intent.ExpiresAt) {
                    this.pending.Remove(person);
                    return (ConfirmationResult.Expired, intent);
                }
                if (!ChannelAcceptable(intent.Channel, channel)) {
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
