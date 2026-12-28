namespace SecondBot.Client {
    // 名前パラメータが曖昧で聞き返した後の「明確化待ち」保留
    // (issue #163 第2段階)。SitClarification と同じ作法:
    //
    // - 保留は相手 (UUID) ごと1件・チャンネル固定・90秒・試行上限。
    //   別人の答えやチャンネル違いでは消費しない (乗っ取り防止)。
    // - 答えは番号・候補名の断片・(候補1件のとき) はい/いいえ
    //   だけ。別話題・否定・期限切れで破棄する。
    // - 伝言本文などのペイロードはメモリ内だけに保持し、保存
    //   しない。診断ログには結果/理由だけを出し、名前・UUID・
    //   本文は出さない。
    internal sealed record ParameterClarifyPending(
        string Kind, int Channel, bool Addressed, string Source,
        bool IsGemini, int Attempts, DateTimeOffset ExpiresAt,
        IReadOnlyList<ParameterCandidates.Candidate> Candidates,
        string Body = "", string Language = "", bool Natural = false);

    internal sealed class ParameterClarification {
        internal static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(90);
        internal const int MaxPending = 32;
        internal const int MaxAttempts = 2;

        private readonly Dictionary<string, ParameterClarifyPending> pending = new();
        private readonly object gate = new();

        internal void Set(string person, ParameterClarifyPending item,
                DateTimeOffset now) {
            lock (this.gate) {
                foreach (string stale in this.pending
                        .Where(pair => now >= pair.Value.ExpiresAt)
                        .Select(pair => pair.Key).ToArray())
                    this.pending.Remove(stale);
                this.pending[person] = item;
                while (this.pending.Count > MaxPending) {
                    string oldest = this.pending
                        .OrderBy(pair => pair.Value.ExpiresAt).First().Key;
                    this.pending.Remove(oldest);
                }
            }
        }

        internal void Clear(string person) {
            lock (this.gate) this.pending.Remove(person);
        }

        // 次の発言を保留と照合する。保留が無ければ Pending=null。
        // Chosen が返れば候補確定。Reason が ambiguous-answer なら
        // 呼び出し側は上限まで聞き返しを続けられる。それ以外
        // (否定・別話題・期限切れ・チャンネル違い) は破棄済み。
        internal (ParameterClarifyPending? Pending,
                ParameterCandidates.Candidate? Chosen, string Reason)
                Incoming(string person, string text, int channel,
                    DateTimeOffset now) {
            lock (this.gate) {
                if (!this.pending.TryGetValue(person, out var item))
                    return (null, null, "none");
                this.pending.Remove(person);
                if (now >= item.ExpiresAt) return (item, null, "expired");
                // 公開発の聞き返しは同一UUIDのIM回答も受ける
                // (候補リストは元々IM送付。IM発への公開回答は受けない)。
                if (!IntentConfirmation.ChannelAcceptable(item.Channel, channel))
                    return (item, null, "channel-changed");
                if (ParameterCandidates.IsNegative(text))
                    return (item, null, "negative");
                if (item.Candidates.Count == 1
                        && ParameterCandidates.IsAffirmative(text))
                    return (item, item.Candidates[0], "affirmative");
                var chosen = ParameterCandidates.ResolveAnswer(
                    text, item.Candidates, out string reason);
                return (item, chosen, reason);
            }
        }
    }
}
