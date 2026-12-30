namespace SecondBot.Client {
    // ログイン失敗時の再試行判定 (issue #149)。
    //
    // 2026-12-24、一時的なネットワーク不調でログインに失敗したまま
    // 再試行されず約5時間42分不在になった。失敗したらプロセス内で
    // 間隔を空けて再ログインを試みるが、認証失敗を繰り返すと
    // アカウントロックやサーバー側制限を招きかねないため、
    // 失敗理由を分類して試し方を変える:
    //   - 一時エラーと明示できるもの: 5分間隔で最大12時間まで試す
    //   - 恒久的失敗 (パスワード誤り等): 合計2回で打ち切る
    //   - 分類不能: 合計5回で打ち切る (未知のエラーを無期限に
    //     試し続けない。分類は診断ログの理由文で後から調整できる)
    public enum LoginFailureKind {
        Transient,
        Permanent,
        Unknown,
    }

    public static class LoginRetry {
        public static readonly TimeSpan MaxTransientDuration = TimeSpan.FromHours(12);
        public const int MaxPermanentFailures = 2;
        public const int MaxUnknownFailures = 5;

        // 恒久的失敗とみなす言い回し。認証まわりはここで止める。
        private static readonly string[] PermanentPhrases = {
            "password",
            "incorrect",
            "invalid credentials",
            "not authorized",
            "unauthorized",
            "account is suspended",
            "account has been suspended",
            "suspended",
            "banned",
            "does not exist",
            "no such account",
            "account not found",
        };

        // 一時エラーと明示できる言い回し (ポジティブリスト)。
        // ここに無い理由は Unknown として回数上限で止める。
        private static readonly string[] TransientPhrases = {
            "temporarily unavailable",
            "resource temporarily unavailable",
            "service unavailable",
            "timeout",
            "timed out",
            "connection",
            "could not connect",
            "unable to connect",
            "network",
            "dns",
            "name resolution",
            "socket",
            "unreachable",
            "refused",
            "connection reset",
            "try again",
            "logging you out",
            "502",
            "503",
            "504",
        };

        public static LoginFailureKind Classify(string? message) {
            if (string.IsNullOrWhiteSpace(message)) return LoginFailureKind.Unknown;
            string text = message.ToLowerInvariant();
            foreach (string phrase in PermanentPhrases) {
                if (text.Contains(phrase)) return LoginFailureKind.Permanent;
            }
            foreach (string phrase in TransientPhrases) {
                if (text.Contains(phrase)) return LoginFailureKind.Transient;
            }
            return LoginFailureKind.Unknown;
        }

        // 再試行判定に使う失敗回数。ファイル側 (前回プロセス分含む) と
        // メモリ内カウントの大きい方を使う。ファイルに書けない場合も
        // メモリ内カウントで判定が効く (issue #200)。
        public static int EffectiveFailureCount(int memoryCount, int fileCount) =>
            Math.Max(memoryCount, fileCount);

        // 次の再試行までの待ち時間。null なら打ち切り。
        // failureCount は今回の失敗を含めた連続失敗回数 (1始まり)、
        // elapsed は最初の失敗からの経過時間。
        public static TimeSpan? NextDelay(
                LoginFailureKind kind, int failureCount, TimeSpan elapsed) {
            switch (kind) {
                case LoginFailureKind.Permanent:
                    if (failureCount >= MaxPermanentFailures) return null;
                    break;
                case LoginFailureKind.Unknown:
                    if (failureCount >= MaxUnknownFailures) return null;
                    break;
                case LoginFailureKind.Transient:
                    if (elapsed >= MaxTransientDuration) return null;
                    break;
            }
            // 30秒 → 1分 → 2分 → 5分で頭打ち。
            double seconds = failureCount switch {
                <= 1 => 30,
                2 => 60,
                3 => 120,
                _ => 300,
            };
            return TimeSpan.FromSeconds(seconds);
        }
    }
}
