using SecondBot.Client;

// イベント混雑検知 (EventCrowdWatch) のテスト。
// 人数の数字だけから、増えたときだけ入り、減るまで出ず、
// 境界で行ったり来たりしないことを確認する。
public class EventCrowdWatchTests {
    private static readonly DateTime T0 = new DateTime(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    // 30秒間隔で count を n 回与える
    private static EventCrowdTransition Feed(EventCrowdWatch w, int count, ref DateTime t, int times = 1) {
        var result = EventCrowdTransition.None;
        for (int i = 0; i < times; i++) {
            var one = w.Observe(count, t);
            if (result == EventCrowdTransition.None) result = one;
            t = t.AddSeconds(30);
        }
        return result;
    }

    [Fact]
    public void EntersOnlyWhenCrowdRises() {
        var w = new EventCrowdWatch();
        var t = T0;
        // 普段は2人
        Assert.Equal(EventCrowdTransition.None, Feed(w, 2, ref t, 4));
        // 9人へ増える: 1回目では入らず、2回連続で入る
        Assert.Equal(EventCrowdTransition.None, Feed(w, 9, ref t));
        Assert.Equal(EventCrowdTransition.Entered, Feed(w, 9, ref t));
        Assert.True(w.Active);
        Assert.Equal(2, w.LastEnterBaseline);
    }

    [Fact]
    public void DoesNotEnterWhenAlreadyCrowdedFromStart() {
        // 最初から混んでいる場所に着いただけでは入らない
        // (増え方を見ているため)。
        var w = new EventCrowdWatch();
        var t = T0;
        for (int i = 0; i < 10; i++) {
            Assert.Equal(EventCrowdTransition.None, Feed(w, 10, ref t));
        }
        Assert.False(w.Active);
    }

    [Fact]
    public void DoesNotEnterOnSmallRise() {
        var w = new EventCrowdWatch();
        var t = T0;
        Feed(w, 5, ref t, 4);
        // 5→8 は絶対数は足りるが増え方 (+4) が足りない
        Assert.Equal(EventCrowdTransition.None, Feed(w, 8, ref t, 3));
        Assert.False(w.Active);
    }

    [Fact]
    public void ExitsOnlyAfterCrowdThinsAndSettles() {
        var w = new EventCrowdWatch();
        var t = T0;
        Feed(w, 2, ref t, 4);
        Feed(w, 9, ref t, 2);
        Assert.True(w.Active);
        // 最短継続 (5分) の間は減っても出ない
        Assert.Equal(EventCrowdTransition.None, Feed(w, 3, ref t, 6));
        Assert.True(w.Active);
        // 5分を超え、3人以下が3分続いたら出る
        var result = Feed(w, 3, ref t, 14);
        Assert.Equal(EventCrowdTransition.Exited, result);
        Assert.False(w.Active);
    }

    [Fact]
    public void HysteresisKeepsStateBetweenThresholds() {
        var w = new EventCrowdWatch();
        var t = T0;
        Feed(w, 2, ref t, 4);
        Feed(w, 9, ref t, 2);
        Assert.True(w.Active);
        // 入る条件 (8) と出る条件 (4) の間 (6人) では出ない
        Assert.Equal(EventCrowdTransition.None, Feed(w, 6, ref t, 20));
        Assert.True(w.Active);
    }

    [Fact]
    public void MaxDurationForcesExit() {
        var w = new EventCrowdWatch();
        var t = T0;
        Feed(w, 2, ref t, 4);
        Feed(w, 9, ref t, 2);
        Assert.True(w.Active);
        // 人数が減らなくても60分で必ず戻る (AFK残留対策)
        var result = Feed(w, 9, ref t, 130);
        Assert.Equal(EventCrowdTransition.Exited, result);
        Assert.False(w.Active);
    }

    [Fact]
    public void CooldownPreventsImmediateReentry() {
        var w = new EventCrowdWatch();
        var t = T0;
        Feed(w, 2, ref t, 4);
        Feed(w, 9, ref t, 2);
        Feed(w, 3, ref t, 20);
        Assert.False(w.Active);
        // 終了直後にまた増えても、クールダウン中は入らない
        Assert.Equal(EventCrowdTransition.None, Feed(w, 12, ref t, 2));
        Assert.False(w.Active);
    }

    [Fact]
    public void ResetClearsState() {
        var w = new EventCrowdWatch();
        var t = T0;
        Feed(w, 2, ref t, 4);
        Feed(w, 9, ref t, 2);
        Assert.True(w.Active);
        w.Reset();
        Assert.False(w.Active);
    }

    [Fact]
    public void ChooseEdgeChairPicksFarthestFromCentroid() {
        var candidates = new List<(float, float)> {
            (3f, 4f),    // 近いが重心にも近い
            (10f, 18f),  // 重心から一番遠い = 端っこ
            (6f, 9f),
        };
        Assert.Equal(1, EventCrowdWatch.ChooseEdgeChair(candidates, 20f));
    }

    [Fact]
    public void ChooseEdgeChairSkipsTooFarAndEmpty() {
        var far = new List<(float, float)> { (25f, 30f) };
        Assert.Equal(-1, EventCrowdWatch.ChooseEdgeChair(far, 20f));
        Assert.Equal(-1, EventCrowdWatch.ChooseEdgeChair(
            new List<(float, float)>(), 20f));
    }

    [Fact]
    public void PlaceFlagDefaultsOff() {
        // 公開版既定は安全側: フラグ未指定は false
        var place = new PatrolPlace();
        Assert.False(place.EventSitOnCrowd);
        Assert.False(place.EventJoinOnCrowd);
    }

    [Fact]
    public void ResolvePlaceModeIsExclusiveWithSitWinning() {
        Assert.Equal(EventCrowdPlaceMode.None,
            EventCrowdWatch.ResolvePlaceMode(false, false, out bool c0));
        Assert.False(c0);
        Assert.Equal(EventCrowdPlaceMode.Sit,
            EventCrowdWatch.ResolvePlaceMode(true, false, out bool c1));
        Assert.False(c1);
        Assert.Equal(EventCrowdPlaceMode.Join,
            EventCrowdWatch.ResolvePlaceMode(false, true, out bool c2));
        Assert.False(c2);
        // 両方 true は安全側の Sit 優先で conflict を返す (排他)
        Assert.Equal(EventCrowdPlaceMode.Sit,
            EventCrowdWatch.ResolvePlaceMode(true, true, out bool c3));
        Assert.True(c3);
    }

    [Fact]
    public void ChooseJoinTargetApproachesCentroid() {
        // 自分 (10,0)、重心 (0,0): 重心から3mの自分側 = (3,0)
        var target = EventCrowdWatch.ChooseJoinTarget(
            (10f, 0f), (0f, 0f), new List<(float, float)>());
        Assert.NotNull(target);
        Assert.Equal(3f, target.Value.X, 3);
        Assert.Equal(0f, target.Value.Y, 3);
    }

    [Fact]
    public void ChooseJoinTargetNullWhenAlreadyNear() {
        // 重心から2m以内にいたら寄る必要なし
        Assert.Null(EventCrowdWatch.ChooseJoinTarget(
            (2f, 0f), (0f, 0f), new List<(float, float)>()));
    }

    [Fact]
    public void ChooseJoinTargetPullsBackWhenBlocked() {
        // 目標点 (3,0) に他のアバターがいたら、自分側へ引く。
        // (4,0) は塞いだ相手から1.0mで clearance 1.2m 内なので、
        // 次の (5,0) が選ばれる。塞がれ続けたら null (割り込まない)
        var blocked = new List<(float, float)> { (3f, 0f) };
        var target = EventCrowdWatch.ChooseJoinTarget(
            (10f, 0f), (0f, 0f), blocked);
        Assert.NotNull(target);
        Assert.Equal(5f, target.Value.X, 3);

        var allBlocked = new List<(float, float)> {
            (3f, 0f), (4f, 0f), (5f, 0f), (6f, 0f),
        };
        Assert.Null(EventCrowdWatch.ChooseJoinTarget(
            (10f, 0f), (0f, 0f), allBlocked));
    }

    [Fact]
    public void SensitivePresetEntersEarlierThanNormal() {
        // きびしめ (6人/+3) は 3→6 で入る。ふつう (8人/+4) は入らない
        var sensitive = new EventCrowdWatch(
            EventCrowdThresholds.For(EventCrowdSensitivity.Sensitive));
        var t = T0;
        Feed(sensitive, 3, ref t, 4);
        Feed(sensitive, 6, ref t, 1);
        Assert.Equal(EventCrowdTransition.Entered, Feed(sensitive, 6, ref t, 1));

        var normal = new EventCrowdWatch();
        t = T0;
        Feed(normal, 3, ref t, 4);
        Assert.Equal(EventCrowdTransition.None, Feed(normal, 6, ref t, 3));
        Assert.False(normal.Active);
    }

    [Fact]
    public void LoosePresetNeedsBiggerCrowd() {
        // ゆるめ (10人/+5) は 2→9 では入らず、2→10 で入る
        var loose = new EventCrowdWatch(
            EventCrowdThresholds.For(EventCrowdSensitivity.Loose));
        var t = T0;
        Feed(loose, 2, ref t, 4);
        Assert.Equal(EventCrowdTransition.None, Feed(loose, 9, ref t, 3));
        Assert.Equal(EventCrowdTransition.Entered, Feed(loose, 10, ref t, 2));
    }

    [Fact]
    public void ForceExitReturnsToNormalWithLongCooldown() {
        var w = new EventCrowdWatch();
        var t = T0;
        Feed(w, 2, ref t, 4);
        Feed(w, 9, ref t, 2);
        Assert.True(w.Active);
        Assert.Equal(EventCrowdTransition.Exited, w.ForceExit(t));
        Assert.False(w.Active);
        // 解除後30分は、同じ増え方でも入り直さない
        Assert.Equal(EventCrowdTransition.None, Feed(w, 2, ref t, 4));
        Assert.Equal(EventCrowdTransition.None, Feed(w, 9, ref t, 10));
        Assert.False(w.Active);
        // Active でないときの ForceExit は何もしない
        Assert.Equal(EventCrowdTransition.None, w.ForceExit(t));
    }

    [Fact]
    public void SummaryTracksWindowMinMaxAndLastCount() {
        var w = new EventCrowdWatch();
        var t = T0;
        Feed(w, 3, ref t, 2);
        Feed(w, 7, ref t, 1);
        Feed(w, 5, ref t, 1);
        Assert.Equal(5, w.LastCount);
        Assert.Equal(3, w.WindowMin);
        Assert.Equal(7, w.WindowMax);
    }
}
