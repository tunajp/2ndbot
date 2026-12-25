using SecondBot.Client;

internal static class LoginRetryTests {
    public static void Run() {
        TestClassifyTransient();
        TestClassifyPermanent();
        TestClassifyUnknown();
        TestBackoff();
        TestPermanentGivesUp();
        TestUnknownGivesUp();
        TestTransientDurationCap();
    }

    static void TestClassifyTransient() {
        // 2026-12-24の実障害の理由文。
        if (LoginRetry.Classify(
                "Resource temporarily unavailable (login.agni.lindenlab.com:443)")
                != LoginFailureKind.Transient)
            throw new Exception("temporarily unavailable should be transient");
        if (LoginRetry.Classify("Unable to connect to login server")
                != LoginFailureKind.Transient)
            throw new Exception("unable to connect should be transient");
        if (LoginRetry.Classify("The operation timed out")
                != LoginFailureKind.Transient)
            throw new Exception("timed out should be transient");
    }

    static void TestClassifyPermanent() {
        if (LoginRetry.Classify("The password you entered is incorrect")
                != LoginFailureKind.Permanent)
            throw new Exception("wrong password should be permanent");
        if (LoginRetry.Classify("Your account has been suspended")
                != LoginFailureKind.Permanent)
            throw new Exception("suspended should be permanent");
    }

    static void TestClassifyUnknown() {
        if (LoginRetry.Classify("Something went wrong")
                != LoginFailureKind.Unknown)
            throw new Exception("unlisted reason should be unknown");
        if (LoginRetry.Classify("") != LoginFailureKind.Unknown)
            throw new Exception("empty reason should be unknown");
        if (LoginRetry.Classify(null) != LoginFailureKind.Unknown)
            throw new Exception("null reason should be unknown");
    }

    static void TestBackoff() {
        var zero = TimeSpan.Zero;
        if (LoginRetry.NextDelay(LoginFailureKind.Transient, 1, zero)
                != TimeSpan.FromSeconds(30))
            throw new Exception("first delay should be 30s");
        if (LoginRetry.NextDelay(LoginFailureKind.Transient, 2, zero)
                != TimeSpan.FromSeconds(60))
            throw new Exception("second delay should be 60s");
        if (LoginRetry.NextDelay(LoginFailureKind.Transient, 3, zero)
                != TimeSpan.FromSeconds(120))
            throw new Exception("third delay should be 120s");
        if (LoginRetry.NextDelay(LoginFailureKind.Transient, 4, zero)
                != TimeSpan.FromSeconds(300))
            throw new Exception("fourth delay should be 300s");
        if (LoginRetry.NextDelay(LoginFailureKind.Transient, 20, zero)
                != TimeSpan.FromSeconds(300))
            throw new Exception("delay should cap at 300s");
    }

    static void TestPermanentGivesUp() {
        if (LoginRetry.NextDelay(LoginFailureKind.Permanent, 1, TimeSpan.Zero) == null)
            throw new Exception("permanent should retry once");
        if (LoginRetry.NextDelay(
                LoginFailureKind.Permanent, LoginRetry.MaxPermanentFailures, TimeSpan.Zero)
                != null)
            throw new Exception("permanent should give up at the cap");
    }

    static void TestUnknownGivesUp() {
        if (LoginRetry.NextDelay(
                LoginFailureKind.Unknown, LoginRetry.MaxUnknownFailures - 1, TimeSpan.Zero)
                == null)
            throw new Exception("unknown should retry below the cap");
        if (LoginRetry.NextDelay(
                LoginFailureKind.Unknown, LoginRetry.MaxUnknownFailures, TimeSpan.Zero)
                != null)
            throw new Exception("unknown should give up at the cap");
    }

    static void TestTransientDurationCap() {
        if (LoginRetry.NextDelay(LoginFailureKind.Transient, 100,
                LoginRetry.MaxTransientDuration - TimeSpan.FromMinutes(1)) == null)
            throw new Exception("transient should retry within the duration cap");
        if (LoginRetry.NextDelay(LoginFailureKind.Transient, 100,
                LoginRetry.MaxTransientDuration) != null)
            throw new Exception("transient should give up at the duration cap");
    }
}
