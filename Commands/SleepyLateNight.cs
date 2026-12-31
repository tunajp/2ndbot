namespace SecondBot.Client {

    // 夜遅くは眠そうな発言 (issue #140)。
    // 日本時間23時〜翌5時未満の返答で、たまにだけ短いあくびや眠気の
    // 一言を混ぜるよう、システム指示へ固定文を足すための判定。
    //
    // - 毎回眠いと言わないよう、指示を出すのは2時間に1回まで
    //   (相手ごとではなく全体で1回。深夜の静かな場所で全員に
    //   あくびを見せる形になるため)。
    // - 相手の発言はシステム指示へ引用しない。固定文だけを足すので
    //   プロンプトインジェクションの面は増えない。
    // - 指示には、相手を急かさない・会話を切り上げない・重要な内容を
    //   省略しないことを明記する。
    public class SleepyLateNight {
        // 深夜とみなす日本時間の範囲 [23時, 翌5時)。
        // 22時台はまだ夜の活動時間 (巡回先のイベント等) なので含めない。
        public const int StartHourJst = 23;
        public const int EndHourJst = 5;
        public static readonly TimeSpan Cooldown = TimeSpan.FromHours(2);

        private readonly object gate = new object();
        private DateTime? lastInstructionAtUtc;
        private readonly RuntimeStateStore? runtimeState;

        public SleepyLateNight(RuntimeStateStore? runtimeState = null) {
            this.runtimeState = runtimeState;
            if (runtimeState != null) {
                this.lastInstructionAtUtc = RuntimeStateStore.ParseUtc(
                    runtimeState.Snapshot().SleepyLastUtc, DateTime.UtcNow);
            }
        }

        public static bool IsLateNightJst(DateTime jst) {
            return jst.Hour >= StartHourJst || jst.Hour < EndHourJst;
        }

        // 今の返答に眠そうな一言の指示を足してよいか。
        // 足してよい場合はクールダウンをここで消費し、診断ログ用の
        // 日本時間 (HH:mm) を返す。足さない場合は null。
        public string? TryInstruction(DateTime utcNow) {
            DateTime jst = utcNow.AddHours(9);
            if (!IsLateNightJst(jst)) return null;
            lock (this.gate) {
                if (this.lastInstructionAtUtc is DateTime last
                    && utcNow - last < Cooldown) return null;
                this.lastInstructionAtUtc = utcNow;
            }
            this.runtimeState?.Update(d =>
                d.SleepyLastUtc = RuntimeStateStore.FormatUtc(utcNow));
            return jst.ToString("HH:mm");
        }

        // 眠そうな一言を混ぜるための固定のシステム指示。発言内容は含めない。
        public static string Instruction() {
            return "\n今は夜遅いので、少し眠そうにしてください。返答のどこかで短いあくびや眠気の一言を"
            + "自然に1回だけ混ぜてください（例:「ふぁ…」「ちょっと眠くなってきたかも」）。"
            + "ただし相手を急かしたり、会話を切り上げたり、聞かれたことへの答えや重要な内容を"
            + "省略したりしないでください。眠そうなのは雰囲気だけで、返答自体は普通に続けてください。";
        }
    }
}
