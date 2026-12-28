using System.Text.RegularExpressions;

namespace SecondBot.Client {
    // 座る対象が曖昧で聞き返した後の「明確化待ち」保留 (issue #163)。
    //
    // 実地事例 (2026-12-27): 「横の椅子に座って」→聞き返し→
    // 「ボクの右の椅子がいいな」が通常雑談として処理され、
    // 「座るね」と言いながら座らなかった。聞き返しに状態を持たせ、
    // 同じ相手・同じチャンネル・期限内の短い方向/席の答えだけを
    // 元の依頼と合成して候補選択を再実行する。
    //
    // - 希望表明 (「右の椅子がいいな」) の受け皿拡張は保留中だけ。
    //   一般発言では拾わない (誤発動防止)。
    // - 否定・別話題・期限切れ・チャンネル違いで破棄する。
    // - 保留は相手ごと1件・全体上限つき・メモリ内のみ。
    // - 診断ログには結果/理由だけを出し、発言・名前・UUIDは出さない。
    internal enum SitClarifyAnswer { None, Direction, Negative }

    internal sealed record SitClarifyPending(string OriginalMessage, int Channel,
        bool Addressed, string Source, bool IsGemini, int Attempts,
        DateTimeOffset ExpiresAt);

    internal sealed class SitClarification {
        internal static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(90);
        internal const int MaxPending = 32;
        internal const int MaxAttempts = 2;

        private readonly Dictionary<string, SitClarifyPending> pending = new();
        private readonly object gate = new();

        internal void Set(string person, SitClarifyPending item, DateTimeOffset now) {
            lock (this.gate) {
                // 期限切れを掃除し、全体上限を超えたら古いものから捨てる
                // (多数の相手による保留の膨張防止)。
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

        // 次の発言を保留と照合する。保留が無ければ None。
        // 方向/席の短い答え・否定は保留を消費し、それ以外
        // (別話題・期限切れ・チャンネル違い) は破棄して None。
        internal (SitClarifyPending? Pending, SitClarifyAnswer Answer, string Reason)
                Incoming(string person, string text, int channel, DateTimeOffset now) {
            lock (this.gate) {
                if (!this.pending.TryGetValue(person, out var item))
                    return (null, SitClarifyAnswer.None, "none");
                this.pending.Remove(person);
                if (now >= item.ExpiresAt)
                    return (item, SitClarifyAnswer.None, "expired");
                // 公開発の聞き返しは同一UUIDのIM回答も受ける
                // (確認待ちと同じ作法。IM発への公開回答は受けない)。
                if (!IntentConfirmation.ChannelAcceptable(item.Channel, channel))
                    return (item, SitClarifyAnswer.None, "channel-changed");
                var answer = ClassifyAnswer(text, out string reason);
                return (item, answer, reason);
            }
        }

        private static readonly Regex negative = new(
            @"^(?:やめて|やっぱりいい|やっぱいい|いいや|座らなくていい|座らないで|キャンセル|取り消し"
            + @"|no|nope|cancel|never mind|forget it)[。.!！]?$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        // 短い方向/席フレーズだけ。長い文中のキーワード
        // (第三者との会話等) を拾わないよう、長さと形を絞る。
        private static readonly Regex directionOrSeat = new(
            @"右|左|みぎ|ひだり|正面|目の前|手前|前|後ろ|うしろ|横|隣|近く|そば|椅子|ソファ|ベンチ|スツール|席|それ|あれ|これ|そこ|近い|遠い"
            + @"|\b(right|left|front|behind|beside|next|chair|sofa|bench|stool|seat|that one|this one|closer|farther)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex excluded = new(
            @"「|『|座った|座ってた|昨日|踊|テレポ|ついてき|follow|dance|teleport",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex seatWord = new(
            @"椅子|ソファ|ベンチ|スツール|席|\b(chair|sofa|bench|stool|seat)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex directionPhrase = new(
            @"^(右|左|みぎ|ひだり|正面|目の前|手前|前|後ろ|うしろ|横|隣|近く|そば|それ|あれ|これ|そこ|近い方|遠い方)"
            + @"|のやつ|がいい|でいい|だよ$|\b(right|left|front|behind|beside|closer|farther)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        internal static SitClarifyAnswer ClassifyAnswer(string? text, out string reason) {
            string value = (text ?? "").Trim();
            if (negative.IsMatch(value)) {
                reason = "negative";
                return SitClarifyAnswer.Negative;
            }
            // 席の言葉を含む短文か、方向フレーズの形をした短文だけ。
            // 「それは右の人の言う通りだね」のような第三者との会話は
            // キーワードを含んでも拾わない。
            bool isAnswer = value.Length is > 0 and <= 40
                && !value.Contains('\n')
                && !excluded.IsMatch(value)
                && directionOrSeat.IsMatch(value)
                && (seatWord.IsMatch(value)
                    || (value.Length <= 20 && directionPhrase.IsMatch(value)));
            if (!isAnswer) {
                reason = "other-topic";
                return SitClarifyAnswer.None;
            }
            reason = "direction";
            return SitClarifyAnswer.Direction;
        }
    }
}
