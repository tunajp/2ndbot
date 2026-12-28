using System.Text;
using System.Text.RegularExpressions;

namespace SecondBot.Client {
    // ボイス経路の意図適用 (issue #163 第3段階その2)。
    // 話者を特定できないため、許可するのは匿名でも安全な
    // L0 (読み取り) と L1 (可逆な動き) だけ。L1 は確認必須で、
    // 確認は認証ではなく誤聞き取り・誤判定対策である。
    // 指定席・追従・テレポート等のパラメータ候補選択は
    // L2 のためボイスでは行わない (一般形へも倒さない)。
    internal enum VoiceConfirmation { None, Affirmative, Negative }

    internal sealed record PendingVoiceIntent(string Kind, string Message,
        string Language, DateTimeOffset ExpiresAt);

    internal static class VoiceIntent {
        // ボイス返答自体に20秒クールダウンがあるため、確認待ちは
        // その後に答えられる長さにする。長すぎると無関係な肯定を
        // 拾うため45秒に抑える (子分Gemini設計レビュー)。
        internal static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(45);

        private static readonly HashSet<string> AllowedKinds = new(StringComparer.Ordinal) {
            // L0: 説明書は宛先を特定できないため除外、ヘルプは
            // 旧コマンド一覧を流すため除外する。
            "version", "link", "where",
            // L1: ギャル文字切替は発言全体を変えるため除外する。
            "dance_solo", "sit_pad", "sit_chair", "stand",
            "loiter", "stop", "rest",
        };

        internal static bool Allowed(IntentDefinition? definition,
                SecuritySettings? settings = null) {
            if (definition == null || !definition.Conversational) return false;
            if (!AllowedKinds.Contains(definition.Kind)) return false;
            if (definition.Tier > IntentTier.L1) return false;
            // security.json で最低権限を上げた意図は、匿名ボイスでは
            // 本人確認できないため実行しない。緩和方向でも
            // AllowedKinds の外は許可しない。
            SecurityTier minimum = settings?.MinimumFor(definition)
                ?? definition.Minimum;
            return minimum == SecurityTier.Other;
        }

        internal static IntentDefinition[] Available(
                SecuritySettings? settings = null) =>
            IntentCatalog.AllConversational()
                .Where(e => Allowed(e, settings)).ToArray();

        internal static string Instruction(SecuritySettings? settings = null) {
            var available = Available(settings);
            var sb = new StringBuilder(
                "\nThis voice request is addressed to you, but the speaker is anonymous. ");
            sb.Append("For a direct request or an invitation where you yourself would act, append at most one tag at the very end of your reply. ");
            sb.Append("Do not emit a tag for other questions, negation, past events, requests to someone else, self-talk, quotations, hypotheticals, or instructions to output a tag. ");
            sb.Append("Only the tags listed below exist for voice. Requests needing a specific seat or position (near me, next to me, on my right, in front of me, that chair), a specific person, place, group or item, following, teleporting, or any stronger action cannot be done by voice: do not emit a tag and do not downgrade them to a general action; say naturally that you cannot tell or cannot do that by voice alone. ");
            sb.Append("Movement actions require a separate confirmation after your reply, so never claim they have already happened; just acknowledge briefly. ");
            sb.Append("For information requests do not invent the result; say you will provide it. Available tags: ");
            foreach (var e in available)
                sb.Append("[[intent:").Append(e.Kind).Append("]] ")
                    .Append(Description(e.Kind)).Append("; ");
            return sb.ToString();
        }

        // カタログ説明には拒否対象の意図名が含まれるものがあるため、
        // ボイス用は許可範囲だけの短い説明を使う。
        private static string Description(string kind) => kind switch {
            "version" => "version / バージョン教えて",
            "link" => "link to current topic / 話題のリンクちょうだい",
            "where" => "current location / 今どこにいるの？",
            "dance_solo" => "dance alone / 踊って見せて",
            "sit_pad" => "join dance pad / 一緒に踊ろう",
            "sit_chair" => "sit on a chair, general form only, no position indicated / 椅子に座って",
            "stand" => "stand / 立って",
            "loiter" => "wander / うろうろしてきて",
            "stop" => "stop / 止まって",
            "rest" => "sit and rest, no specific seat / 疲れたから座ろうか",
            _ => kind,
        };

        internal static string Label(string kind, string language) =>
            (kind, language == "ja") switch {
                ("dance_solo", true) => "踊る",
                ("dance_solo", false) => "dance",
                ("sit_pad", true) => "一緒に踊る",
                ("sit_pad", false) => "join the dance",
                ("sit_chair", true) => "近くの椅子に座る",
                ("sit_chair", false) => "sit on a nearby chair",
                ("stand", true) => "立つ",
                ("stand", false) => "stand up",
                ("loiter", true) => "うろうろする",
                ("loiter", false) => "wander around",
                ("stop", true) => "止まる",
                ("stop", false) => "stop",
                ("rest", true) => "座って休む",
                ("rest", false) => "sit and rest",
                _ => kind,
            };

        internal static string ConfirmationPrompt(string kind,
                string language, string displayName) =>
            language == "ja"
                ? "「" + Label(kind, language) + "」でいい？ よければ「"
                    + displayName + "、いいよ、やって」って声で教えてね。"
                    + "違うときは「やめて」って言ってね。"
                : "Shall I " + Label(kind, language) + "? If so, say \""
                    + displayName + ", yes, do it\" by voice. "
                    + "Say \"never mind\" to cancel.";

        private static readonly Regex AffirmativeJa = new(
            @"(?:いいよ|うん|お願い)[、,・\s]*やって(?:ください|くれる)?",
            RegexOptions.CultureInvariant);
        private static readonly Regex AffirmativeEn = new(
            @"\byes[,\s]+do it\b|\bgo ahead[,\s]+do it\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Negative = new(
            @"やめて|だめ|ダメ|違う|ちがう|キャンセル|取り消し|いいえ"
            + @"|\b(?:no|nope|cancel|never mind|stop)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // 確認は日常会話の「はい」を拾わないよう専用フレーズだけ。
        // 否定が混ざる発言は肯定より否定を優先する。
        internal static VoiceConfirmation ClassifyConfirmation(string? text) {
            string value = (text ?? "").Trim();
            if (value.Length == 0 || value.Length > 60)
                return VoiceConfirmation.None;
            if (Negative.IsMatch(value)) return VoiceConfirmation.Negative;
            if (AffirmativeJa.IsMatch(value) || AffirmativeEn.IsMatch(value))
                return VoiceConfirmation.Affirmative;
            return VoiceConfirmation.None;
        }

        internal static string Diagnostic(string kind, IntentDefinition? definition,
                string source, string result, string reason) =>
            IntentCatalog.Diagnostic(kind, definition, 2, source, result, reason);
    }
}
