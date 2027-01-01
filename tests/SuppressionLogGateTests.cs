using SecondBot.Client;

// 抑制ログの間引きゲートのテスト (issue #216)。
internal static class SuppressionLogGateTests {
    public static void Run() {
        var t0 = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var gate = new SuppressionLogGate(
            TimeSpan.FromSeconds(60), 50);

        // 初回は即出す (抑制件数0)
        Assert.True(gate.ShouldLog("daily-limit", t0, out int first));
        Assert.Equal(0, first);

        // 間隔内は出さず、件数だけたまる
        for (int i = 0; i < 10; i++) {
            Assert.False(gate.ShouldLog(
                "daily-limit", t0.AddSeconds(1 + i), out _));
        }
        Assert.Equal(10, gate.SuppressedCount("daily-limit"));

        // 間隔が空いたら、たまった件数つきで要約を出す
        Assert.True(gate.ShouldLog(
            "daily-limit", t0.AddSeconds(61), out int summary));
        Assert.Equal(10, summary);
        Assert.Equal(0, gate.SuppressedCount("daily-limit"));

        // 理由区分が違えば独立に初回を出す
        Assert.True(gate.ShouldLog("coalesced", t0.AddSeconds(62), out int other));
        Assert.Equal(0, other);

        // 件数が閾値たまったら間隔内でも要約を出す
        var countGate = new SuppressionLogGate(
            TimeSpan.FromSeconds(3600), 3);
        Assert.True(countGate.ShouldLog("delaying", t0, out _));
        Assert.False(countGate.ShouldLog("delaying", t0.AddSeconds(1), out _));
        Assert.False(countGate.ShouldLog("delaying", t0.AddSeconds(2), out _));
        Assert.False(countGate.ShouldLog("delaying", t0.AddSeconds(3), out _));
        Assert.True(countGate.ShouldLog(
            "delaying", t0.AddSeconds(4), out int byCount));
        Assert.Equal(3, byCount);

        // 相手別: 同じ理由区分でも相手が違えば初回はそれぞれ出す
        // (相手は salt 付きハッシュで渡す前提。ここではダミーの
        // ハッシュ文字列で分離だけを見る)。
        string hashA = new string('a', 64);
        string hashB = new string('b', 64);
        var perPartner = new SuppressionLogGate(
            TimeSpan.FromSeconds(60), 50);
        Assert.True(perPartner.ShouldLog("delaying", hashA, t0, out _));
        Assert.True(perPartner.ShouldLog("delaying", hashB, t0, out _));

        // 抑制件数は相手ごとに数え、混ざらない
        for (int i = 0; i < 5; i++) {
            Assert.False(perPartner.ShouldLog(
                "delaying", hashA, t0.AddSeconds(1 + i), out _));
        }
        for (int i = 0; i < 2; i++) {
            Assert.False(perPartner.ShouldLog(
                "delaying", hashB, t0.AddSeconds(1 + i), out _));
        }
        Assert.Equal(5, perPartner.SuppressedCount("delaying", hashA));
        Assert.Equal(2, perPartner.SuppressedCount("delaying", hashB));

        // 間隔が空いたときの要約も相手ごと (相手Aの要約に相手Bの
        // 件数は入らない)
        Assert.True(perPartner.ShouldLog(
            "delaying", hashA, t0.AddSeconds(61), out int summaryA));
        Assert.Equal(5, summaryA);
        Assert.Equal(0, perPartner.SuppressedCount("delaying", hashA));
        Assert.Equal(2, perPartner.SuppressedCount("delaying", hashB));
        Assert.True(perPartner.ShouldLog(
            "delaying", hashB, t0.AddSeconds(61), out int summaryB));
        Assert.Equal(2, summaryB);

        // 相手なし (従来形) は相手ありと混ざらない
        Assert.True(perPartner.ShouldLog("delaying", t0, out _));
        Assert.Equal(0, perPartner.SuppressedCount("delaying"));

        // 件数閾値も相手ごとに効く
        var perPartnerCount = new SuppressionLogGate(
            TimeSpan.FromSeconds(3600), 2);
        Assert.True(perPartnerCount.ShouldLog("coalesced", hashA, t0, out _));
        Assert.True(perPartnerCount.ShouldLog("coalesced", hashB, t0, out _));
        Assert.False(perPartnerCount.ShouldLog(
            "coalesced", hashA, t0.AddSeconds(1), out _));
        Assert.False(perPartnerCount.ShouldLog(
            "coalesced", hashA, t0.AddSeconds(2), out _));
        // 相手Bはまだ1件も抑制していないので閾値では出ない
        Assert.False(perPartnerCount.ShouldLog(
            "coalesced", hashB, t0.AddSeconds(3), out _));
        Assert.True(perPartnerCount.ShouldLog(
            "coalesced", hashA, t0.AddSeconds(4), out int byCountA));
        Assert.Equal(2, byCountA);
    }
}
