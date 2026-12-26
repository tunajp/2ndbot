using LibreMetaverse;
using SecondBot.Client;
using System.Text.Json;

internal static class LongTimeNoSeeTests {
    public static void Run() {
        TestBuckets();
        TestInvalidTimes();
        TestHasNoHistory();
        TestInstruction();
        TestFriendNoHistoryInstruction();
        TestGreetingEligibilityAndSource();
        TestContainsGreeting();
        TestPendingCarry();
    }

    static string Time(DateTime t) => t.ToString("yyyy/MM/dd HH:mm:ss");

    static void TestBuckets() {
        var now = new DateTime(2026, 12, 26, 16, 52, 0);
        if (LongTimeNoSee.Bucket(Time(now.AddDays(-13)), now) != null)
            throw new Exception("13 days should not trigger");
        if (LongTimeNoSee.Bucket(Time(now.AddDays(-14)), now) != "two-weeks")
            throw new Exception("14 days should be two-weeks");
        if (LongTimeNoSee.Bucket(Time(now.AddDays(-29)), now) != "two-weeks")
            throw new Exception("29 days should still be two-weeks");
        if (LongTimeNoSee.Bucket(Time(now.AddDays(-30)), now) != "month")
            throw new Exception("30 days should be month");
        if (LongTimeNoSee.Bucket(Time(now.AddDays(-179)), now) != "month")
            throw new Exception("179 days should still be month");
        if (LongTimeNoSee.Bucket(Time(now.AddDays(-180)), now) != "half-year")
            throw new Exception("180 days should be half-year");
        if (LongTimeNoSee.Bucket(Time(now.AddDays(-364)), now) != "half-year")
            throw new Exception("364 days should still be half-year");
        if (LongTimeNoSee.Bucket(Time(now.AddDays(-365)), now) != "year")
            throw new Exception("365 days should be year");
        if (LongTimeNoSee.Bucket(Time(now.AddDays(-365 * 4)), now) != "year")
            throw new Exception("four years should stay in the top bucket");
        if (LongTimeNoSee.Bucket(Time(now.AddHours(-1)), now) != null)
            throw new Exception("an hour ago should not trigger");
    }

    static void TestInvalidTimes() {
        var now = new DateTime(2026, 12, 26, 16, 52, 0);
        if (LongTimeNoSee.Bucket(null, now) != null)
            throw new Exception("null (first talk) should not trigger");
        if (LongTimeNoSee.Bucket("", now) != null)
            throw new Exception("empty should not trigger");
        if (LongTimeNoSee.Bucket("not a time", now) != null)
            throw new Exception("unparsable time should not trigger");
        if (LongTimeNoSee.Bucket("2026-12-01", now) != null)
            throw new Exception("a different format should not trigger");
        if (LongTimeNoSee.Bucket(Time(now.AddDays(1)), now) != null)
            throw new Exception("a future time should not trigger");
    }

    static void TestHasNoHistory() {
        if (!LongTimeNoSee.HasNoHistory(0, null))
            throw new Exception("no turns and no summary should be no history");
        if (!LongTimeNoSee.HasNoHistory(0, "  "))
            throw new Exception("blank summary should be no history");
        if (LongTimeNoSee.HasNoHistory(1, ""))
            throw new Exception("a past turn means there is history");
        if (LongTimeNoSee.HasNoHistory(0, "summary"))
            throw new Exception("a summary means there is history");
    }

    static void TestInstruction() {
        string im = LongTimeNoSee.Instruction("month", isIm: true);
        if (!im.Contains("かなり久しぶり") || !im.Contains("久しぶりだね"))
            throw new Exception("IM instruction should greet warmly");
        string halfYear = LongTimeNoSee.Instruction("half-year", isIm: true);
        if (!halfYear.Contains("ずいぶん久しぶり") || !halfYear.Contains("すごく久しぶりだね"))
            throw new Exception("half-year IM instruction should carry more weight");
        string year = LongTimeNoSee.Instruction("year", isIm: true);
        if (!year.Contains("とても久しぶり") || !year.Contains("すごく久しぶりだね")
                || !year.Contains("本当に嬉しい")) {
            throw new Exception("year IM instruction should carry the most weight");
        }
        // 公開では区分によらず控えめにし、不在期間を推測させない。
        foreach (string bucket in new[] { "two-weeks", "month", "half-year", "year" }) {
            string pub = LongTimeNoSee.Instruction(bucket, isIm: false);
            if (!pub.Contains("また会えて嬉しい") || !pub.Contains("不在期間")
                    || pub.Contains("すごく久しぶり") || pub.Contains("かなり久しぶり")) {
                throw new Exception("public instruction should stay modest for " + bucket);
            }
        }
        // 正確な日数を言わせない・理由を聞かない・本題を省略しない。
        foreach (string text in new[] { im, halfYear, year }) {
            if (!text.Contains("正確な日数") || !text.Contains("理由を聞いたり")
                    || !text.Contains("事務的な回答でも") || !text.Contains("本題の前後")
                    || !text.Contains("深刻な話題や本当に急いでいる場合だけ")
                    || !text.Contains("省略せず")) {
                throw new Exception("instruction should carry the guardrails");
            }
        }
    }

    static void TestFriendNoHistoryInstruction() {
        string im = LongTimeNoSee.FriendNoHistoryInstruction(isIm: true);
        if (!im.Contains("初めまして、でも懐かしい感じがする")
                || !im.Contains("主張せず") || !im.Contains("リストに登録")) {
            throw new Exception("IM friend-no-history instruction should feel nostalgic without claiming memory");
        }
        string pub = LongTimeNoSee.FriendNoHistoryInstruction(isIm: false);
        if (!pub.Contains("会えて嬉しい") || !pub.Contains("推測させる")
                || pub.Contains("懐かしい感じ") || pub.Contains("初めまして")) {
            throw new Exception("public friend-no-history instruction should stay modest");
        }
        foreach (string text in new[] { im, pub }) {
            if (!text.Contains("正確な日数") || !text.Contains("理由を聞いたり")
                    || !text.Contains("事務的な回答でも") || !text.Contains("本題の前後")
                    || !text.Contains("深刻な話題や本当に急いでいる場合だけ")
                    || !text.Contains("省略せず")) {
                throw new Exception("friend-no-history instruction should carry the guardrails");
            }
        }
    }

    static void TestGreetingEligibilityAndSource() {
        // SLフレンドだけでも挨拶対象になるが、由来は分けて記録する。
        // isClose 自体を広げる判定ではないことを、組み合わせで固定する。
        if (LongTimeNoSee.EligibleForFriendNoHistory(false, false))
            throw new Exception("neither list should not be eligible");
        if (!LongTimeNoSee.EligibleForFriendNoHistory(true, false)
                || !LongTimeNoSee.EligibleForFriendNoHistory(false, true)
                || !LongTimeNoSee.EligibleForFriendNoHistory(true, true)) {
            throw new Exception("either list should be eligible for greeting only");
        }
        if (LongTimeNoSee.Source(false, false) != "none"
                || LongTimeNoSee.Source(true, false) != "json"
                || LongTimeNoSee.Source(false, true) != "sl"
                || LongTimeNoSee.Source(true, true) != "both") {
            throw new Exception("greeting source should distinguish json and sl");
        }

        var pending = LongTimeNoSee.NewPending("friend-no-history", "none",
            new DateTime(2026, 12, 26, 17, 0, 0));
        pending.Source = "sl";
        string diagnostic = LongTimeNoSee.Diagnostic(
            pending, type: 1, state: "pending", remaining: 3);
        if (!diagnostic.Contains("source=sl")
                || !diagnostic.Contains("channel=im")) {
            throw new Exception("diagnostic should carry only the source category");
        }
        // 由来は都度照合する一時値で、記憶ファイルへ保存しない。
        string json = JsonSerializer.Serialize(pending);
        if (json.Contains("Source") || json.Contains("\"sl\""))
            throw new Exception("greeting source should not be persisted");

        // 長期不在の迎えでは、リスト由来を診断ログへ混ぜない。
        pending = LongTimeNoSee.NewPending("absence", "year",
            new DateTime(2026, 12, 26, 17, 0, 0));
        pending.Source = "both";
        diagnostic = LongTimeNoSee.Diagnostic(
            pending, type: 0, state: "pending", remaining: 3);
        if (!diagnostic.Contains("source=none"))
            throw new Exception("absence diagnostic should not claim a list source");
    }

    static void TestContainsGreeting() {
        foreach (string text in new[] {
                "久しぶりだね、元気だった？答えはこれだよ。",
                "答えはこれだよ。また会えて嬉しいよ。",
                "会えてうれしいよ。",
                "初めまして、でも懐かしい感じがするね。",
                "Long time no see! The answer is this.",
                "The answer is this. It's been a while.",
                "Good to see you again.",
                "It feels nostalgic somehow.",
            }) {
            if (!LongTimeNoSee.ContainsGreeting(text))
                throw new Exception("greeting should be detected: " + text);
        }
        foreach (string text in new[] {
                "答えはこれだよ。",
                "こんにちは。手続きはこちらです。",
                "Hello. Here is the answer.",
                "Nice to meet you.",
                "",
            }) {
            if (LongTimeNoSee.ContainsGreeting(text))
                throw new Exception("non-greeting should not be detected: " + text);
        }
        if (LongTimeNoSee.ContainsGreeting(null))
            throw new Exception("null should not be a greeting");
    }

    static void TestPendingCarry() {
        string dir = Path.Combine(Path.GetTempPath(),
            "long-time-no-see-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            var uuid = new UUID("11111111-2222-3333-4444-555555555555");
            var other = new UUID("22222222-3333-4444-5555-666666666666");
            var now = new DateTime(2026, 12, 26, 17, 0, 0);
            var store = new ChatMemoryStore(dir);

            // 検知で迎え待ちを作り、並行返答には二重に渡さない。
            var claim = store.ClaimLongTimeNoSee(uuid, "absence", "year", false, now);
            if (!claim.Claimed || claim.Pending == null
                    || claim.Pending.AttemptsLeft != LongTimeNoSee.MaxAttempts) {
                throw new Exception("first claim should create a pending greeting");
            }
            var concurrent = store.ClaimLongTimeNoSee(uuid, null, null, false, now);
            if (concurrent.Claimed || concurrent.Pending == null)
                throw new Exception("concurrent claim should not receive the instruction");

            // 黙る判断・エラー相当の解放では回数を消費しない。
            store.ReleaseLongTimeNoSeeClaim(uuid);
            claim = store.ClaimLongTimeNoSee(uuid, null, null, false, now.AddMinutes(1));
            if (!claim.Claimed || claim.Pending!.AttemptsLeft != LongTimeNoSee.MaxAttempts)
                throw new Exception("release should not consume an attempt");

            // 迎えが出なかった送信済み返答では持ち越し、再起動後も残る。
            string state = store.ResolveLongTimeNoSee(uuid, claim.Pending,
                greeted: false, now.AddMinutes(2), out int remaining);
            if (state != "carry" || remaining != 2)
                throw new Exception("missed greeting should carry with two attempts left");
            var reopened = new ChatMemoryStore(dir);
            claim = reopened.ClaimLongTimeNoSee(uuid, null, null, false, now.AddHours(1));
            if (!claim.Claimed || claim.Pending!.Bucket != "year"
                    || claim.Pending.AttemptsLeft != 2) {
                throw new Exception("pending greeting should survive a restart");
            }

            // 迎えが出れば完了し、次回は出ない。
            state = reopened.ResolveLongTimeNoSee(uuid, claim.Pending,
                greeted: true, now.AddHours(1), out remaining);
            if (state != "completed" || remaining != 0)
                throw new Exception("greeting should complete the pending state");
            claim = reopened.ClaimLongTimeNoSee(uuid, null, null, false, now.AddHours(2));
            if (claim.Pending != null)
                throw new Exception("completed greeting should not return");

            // 履歴なしの仲いい人も持ち越し対象。リストから外れたら取り消す。
            claim = reopened.ClaimLongTimeNoSee(other,
                "friend-no-history", "none", true, now);
            if (!claim.Claimed || claim.Pending!.Kind != "friend-no-history")
                throw new Exception("friend without history should create a pending greeting");
            state = reopened.ResolveLongTimeNoSee(other, claim.Pending,
                greeted: false, now.AddMinutes(1), out remaining);
            if (state != "carry" || remaining != 2)
                throw new Exception("friend greeting should carry after a missed reply");
            claim = reopened.ClaimLongTimeNoSee(other, null, null, false, now.AddMinutes(2));
            if (claim.Pending != null || claim.Cancelled == null)
                throw new Exception("friend greeting should cancel when no longer a friend");

            // SLフレンドだけが由来でも eligible=true として同じ迎え待ちを
            // 持ち越し、どちらのリストからも外れたら取り消す。
            claim = reopened.ClaimLongTimeNoSee(other,
                "friend-no-history", "none", true, now);
            if (!claim.Claimed || claim.Pending!.Kind != "friend-no-history")
                throw new Exception("SL-friend-only greeting should create pending state");
            state = reopened.ResolveLongTimeNoSee(other, claim.Pending,
                greeted: false, now.AddMinutes(1), out remaining);
            if (state != "carry" || remaining != 2)
                throw new Exception("SL-friend-only greeting should carry");
            claim = reopened.ClaimLongTimeNoSee(other, null, null, false, now.AddMinutes(2));
            if (claim.Pending != null || claim.Cancelled == null)
                throw new Exception("greeting should cancel when eligible becomes false");

            // 最大3回の送信済み返答で打ち切る。
            claim = reopened.ClaimLongTimeNoSee(other, "absence", "month", false, now);
            for (int i = 0; i < LongTimeNoSee.MaxAttempts; i++) {
                state = reopened.ResolveLongTimeNoSee(other, claim.Pending!,
                    greeted: false, now.AddMinutes(i + 1), out remaining);
                if (i < LongTimeNoSee.MaxAttempts - 1) {
                    if (state != "carry")
                        throw new Exception("greeting should carry until the attempt limit");
                    claim = reopened.ClaimLongTimeNoSee(other, null, null, false,
                        now.AddMinutes(i + 1));
                }
            }
            if (state != "expired" || remaining != 0)
                throw new Exception("greeting should expire at the attempt limit");

            // 24時間で期限切れになる。
            claim = reopened.ClaimLongTimeNoSee(other, "absence", "month", false, now);
            reopened.ReleaseLongTimeNoSeeClaim(other);
            claim = reopened.ClaimLongTimeNoSee(other, null, null, false,
                now.AddHours(LongTimeNoSee.CarryHours));
            if (claim.Pending != null || claim.Expired == null)
                throw new Exception("greeting should expire after 24 hours");

            // 記憶削除で迎え待ちも消える。
            claim = reopened.ClaimLongTimeNoSee(other, "absence", "month", false, now);
            reopened.Clear(other);
            claim = reopened.ClaimLongTimeNoSee(other, null, null, false, now);
            if (claim.Pending != null)
                throw new Exception("clearing memory should clear the pending greeting");
        } finally {
            Directory.Delete(dir, true);
        }
    }
}
