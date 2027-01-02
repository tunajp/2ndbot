using LibreMetaverse;
using System.Globalization;
using System.Text;

namespace SecondBot.Client {
    public class TeleportCommand : Command {

        private string target;
        private readonly Lang? lang;
        public TeleportCommand(MyClient mclient, Lang? lang = null) {
            this.mclient = mclient;
            this.target = "";
            this.lang = lang;
        }
        public void setTarget(string target) {
            this.target = target;
        }

        // 相手へ言う失敗時の文面。仮想世界側の生のシステム文は
        // 絶対に含めない (issue #222)。言語ファイルにキーが無い・
        // lang 未指定のときは日英の固定文へ落とす。
        internal static string FailedReplyText(Lang? lang, string? language) {
            string code = Lang.Normalize(language);
            string fallback = code == "en"
                ? "Sorry, I couldn't go there just now. Wait a little and ask me again, please."
                : "ごめん、今はそっちへ行けなかったや。少し待ってもう一度言ってみてね。";
            if (lang == null) return fallback;
            string template = lang.GetFor(code, "reply.teleport_failed");
            return template == "reply.teleport_failed" ? fallback : template;
        }

        // 形式違いの案内文。コマンド書式そのものは汎用のまま
        // (goto sim/x/y/z) で、文面だけ言語ファイル化する (issue #222)。
        internal static string UsageReplyText(Lang? lang, string? language) {
            string code = Lang.Normalize(language);
            string fallback = code == "en"
                ? "Usage: goto sim/x/y/z"
                : "使い方は goto sim/x/y/z の形で教えてね。";
            if (lang == null) return fallback;
            string template = lang.GetFor(code, "reply.teleport_usage");
            return template == "reply.teleport_usage" ? fallback : template;
        }

        // 返答言語の決定。発言文から判定できた言語があればそれを優先し、
        // 発言文が無い経路 (意図経由など) では BOT の設定言語
        // (lang.Language、無ければ日本語) を使う。
        internal static string ResolveReplyLanguage(Lang? lang, string? messageLanguage) {
            if (!string.IsNullOrEmpty(messageLanguage))
                return Lang.Normalize(messageLanguage);
            return lang != null ? Lang.Normalize(lang.Language) : "ja";
        }

        // 診断ログ用に生のシステム文を安全化する。制御文字は空白へ
        // 置き換え、長さは上限で切る。相手への返答には使わない。
        internal static string SanitizeLogReason(string? message, int maxLength = 200) {
            if (string.IsNullOrEmpty(message)) return "";
            if (maxLength < 0) maxLength = 0;
            var builder = new StringBuilder(message.Length);
            foreach (char c in message) {
                builder.Append(char.IsControl(c) ? ' ' : c);
            }
            string cleaned = builder.ToString().Trim();
            return cleaned.Length > maxLength
                ? cleaned.Substring(0, maxLength) : cleaned;
        }

        public override void Execute(UUID fromUUID, string fromName, string message ,int type) {
            string language = ResolveReplyLanguage(this.lang,
                NotecardLanguage.Detect(message));
            this.TryTeleport(this.target, fromUUID, type, CultureInfo.CurrentCulture, language);
        }

        internal bool TryTeleport(string destination, UUID fromUUID, int type, IFormatProvider? culture = null, string? replyLanguage = null) {
            culture ??= CultureInfo.InvariantCulture;
            string language = ResolveReplyLanguage(this.lang, replyLanguage);
            string[] tokens = destination.Split('/');
            if (tokens.Length != 4 || string.IsNullOrWhiteSpace(tokens[0])
                    || !float.TryParse(tokens[1], NumberStyles.Float, culture, out float x)
                    || !float.TryParse(tokens[2], NumberStyles.Float, culture, out float y)
                    || !float.TryParse(tokens[3], NumberStyles.Float, culture, out float z)
                    || !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z)) {
                this.mclient.Say(fromUUID, UsageReplyText(this.lang, language), 0, type);
                return false;
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            bool success = this.mclient.Self.TeleportAsync(tokens[0], new Vector3(x, y, z), timeout.Token).GetAwaiter().GetResult();
            if (!success) {
                // 生のシステム文は相手へ出さず、診断ログにだけ残す。
                Console.WriteLine("teleport: failed reason="
                    + SanitizeLogReason(this.mclient.Self.TeleportMessage));
                this.mclient.Say(fromUUID, FailedReplyText(this.lang, language), 0, type);
            }
            return success;
        }

    }
}
