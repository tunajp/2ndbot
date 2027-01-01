using System;
using System.Collections.Generic;

namespace SecondBot.Client {

    // イベントエリアで「人が増えてきたらイベント開始」と判断する
    // 状態機械 (つな発案、2027-01-01)。
    //
    // 設計:
    // - 扱うのは周囲 (20m以内、自分を除く) のアバター人数という
    //   数字だけ。名前・UUIDは保持もログ出力もしない (引数に取らない)。
    // - 入る条件と出る条件に差 (ヒステリシス) を持たせ、境界で
    //   行ったり来たりしない。入る側は「絶対数」と「増え方」の
    //   両方を見る: もともと混んでいる場所に着いただけでは
    //   入らず、増えてきたときだけ入る。
    // - 最大継続時間で必ず通常へ戻す (AFKの人が残った場所で
    //   座りっぱなしにならないため。子分Geminiの設計レビュー採用)。
    // - 終了後は再入クールダウンを置き、座り直しの連打を防ぐ
    //   (同レビュー採用)。
    // - 対象は patrol.json で EventSitOnCrowd=true の場所だけ
    //   (既定 false)。判定はプロセス内のみで永続化しない:
    //   再起動したら通常状態から始まるのが安全側。
    public enum EventCrowdTransition { None, Entered, Exited }

    // 場所ごとのイベント時の振る舞い (2027-01-01夜、つな発案で
    // はっちゃけモードを追加)。Sit = うろうろを止めて端で座る、
    // Join = 集まりへ寄って一緒に盛り上がる。場所フラグ
    // EventSitOnCrowd / EventJoinOnCrowd から決め、両方 true の
    // ときは安全側の Sit を優先する (排他)。
    public enum EventCrowdPlaceMode { None, Sit, Join }

    // 感度プリセット (汎用化、2027-01-01 つな発案)。オーナーは
    // 数値を直接いじらず、event-crowd.json の sensitivity で
    // loose / normal / sensitive の3段階から選ぶ。極端な値を
    // 入れて誤検知を招かないための方式で、数値の
    // 組み合わせはコード側で固定する (Gemini設計レビュー採用)。
    // normal の既定値 (8人/+4) は暫定で、実運用 (GCP版) の
    // shadow データを見て決め直す前提。
    public enum EventCrowdSensitivity { Loose, Normal, Sensitive }

    public readonly record struct EventCrowdThresholds(
        int EnterCount, int EnterRise, int ExitCount) {
        public static EventCrowdThresholds For(EventCrowdSensitivity s) => s switch {
            EventCrowdSensitivity.Loose => new EventCrowdThresholds(10, 5, 5),
            EventCrowdSensitivity.Sensitive => new EventCrowdThresholds(6, 3, 3),
            _ => new EventCrowdThresholds(8, 4, 4),
        };
    }

    public sealed class EventCrowdWatch {
        // 人数のサンプル間隔の想定 (呼び出し側がこの間隔で Observe する)
        public static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(30);
        // 増え方を見る窓
        public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
        // ふつう (normal) プリセットの値。互換のため残す定数で、
        // 実際の判定はコンストラクタで渡したプリセットを使う。
        public const int EnterCount = 8;
        public const int EnterRise = 4;
        // 入る条件: 上記をこの回数連続で満たす (サンプル間隔30秒で1分)
        public const int EnterSamples = 2;
        // ふつう (normal) プリセットの出る条件: 人数がこの数以下
        public const int ExitCount = 4;
        // 出る条件: 低い状態がこの時間続く
        public static readonly TimeSpan ExitDuration = TimeSpan.FromMinutes(3);
        // イベント状態の最短継続 (入ってすぐ出るのを防ぐ)
        public static readonly TimeSpan MinEventDuration = TimeSpan.FromMinutes(5);
        // イベント状態の最長継続 (これを超えたら通常へ戻す)
        public static readonly TimeSpan MaxEventDuration = TimeSpan.FromMinutes(60);
        // 終了後の再入クールダウン
        public static readonly TimeSpan ReenterCooldown = TimeSpan.FromMinutes(10);
        // ベースライン (増え方の起点) は直近この時間より前の
        // サンプルから取る (今のサンプル同士で比べないため)
        public static readonly TimeSpan BaselineLag = TimeSpan.FromMinutes(1);

        private readonly List<KeyValuePair<DateTime, int>> samples
            = new List<KeyValuePair<DateTime, int>>();
        private readonly EventCrowdThresholds thresholds;
        private int enterStreak = 0;
        private DateTime? lowSince = null;
        private DateTime cooldownUntil = DateTime.MinValue;

        public EventCrowdWatch()
            : this(EventCrowdThresholds.For(EventCrowdSensitivity.Normal)) { }

        public EventCrowdWatch(EventCrowdThresholds thresholds) {
            this.thresholds = thresholds;
        }

        public EventCrowdThresholds Thresholds => this.thresholds;

        public bool Active { get; private set; } = false;
        public DateTime ActiveSince { get; private set; } = DateTime.MinValue;
        // 入ったときのベースライン人数 (診断ログ用、数字だけ)
        public int LastEnterBaseline { get; private set; } = 0;
        // 直近に判定へ使ったベースライン人数
        public int LastBaseline { get; private set; } = 0;
        // データ取り用の要約 (数字だけ)。shadow ログと既定値の
        // 見直しに使う。生の要約を残すので、後から別のプリセット
        // でも再判定できる (Gemini設計レビュー)。
        public int LastCount { get; private set; } = 0;
        public int WindowMin { get; private set; } = 0;
        public int WindowMax { get; private set; } = 0;

        public void Reset() {
            this.samples.Clear();
            this.enterStreak = 0;
            this.lowSince = null;
            this.Active = false;
            this.ActiveSince = DateTime.MinValue;
        }

        // 人数を1サンプル与える。状態が変わったら遷移を返す。
        public EventCrowdTransition Observe(int avatarCount, DateTime utcNow) {
            if (avatarCount < 0) avatarCount = 0;
            this.samples.Add(new KeyValuePair<DateTime, int>(utcNow, avatarCount));
            this.samples.RemoveAll(s => utcNow - s.Key > Window);
            this.LastCount = avatarCount;
            if (this.samples.Count > 0) {
                int min = int.MaxValue, max = int.MinValue;
                foreach (var s in this.samples) {
                    if (s.Value < min) min = s.Value;
                    if (s.Value > max) max = s.Value;
                }
                this.WindowMin = min;
                this.WindowMax = max;
            }

            if (this.Active) {
                TimeSpan elapsed = utcNow - this.ActiveSince;
                if (elapsed >= MaxEventDuration) return this.Exit(utcNow);
                if (elapsed >= MinEventDuration) {
                    if (avatarCount <= this.thresholds.ExitCount) {
                        if (this.lowSince == null) this.lowSince = utcNow;
                        if (utcNow - this.lowSince.Value >= ExitDuration)
                            return this.Exit(utcNow);
                    } else {
                        this.lowSince = null;
                    }
                }
                return EventCrowdTransition.None;
            }

            if (utcNow < this.cooldownUntil) {
                this.enterStreak = 0;
                return EventCrowdTransition.None;
            }
            int baseline = this.Baseline(utcNow);
            this.LastBaseline = baseline;
            bool rising = avatarCount >= this.thresholds.EnterCount
                && avatarCount - baseline >= this.thresholds.EnterRise;
            if (!rising) {
                this.enterStreak = 0;
                return EventCrowdTransition.None;
            }
            this.enterStreak++;
            if (this.enterStreak < EnterSamples)
                return EventCrowdTransition.None;
            this.Active = true;
            this.ActiveSince = utcNow;
            this.LastEnterBaseline = baseline;
            this.enterStreak = 0;
            this.lowSince = null;
            return EventCrowdTransition.Entered;
        }

        private EventCrowdTransition Exit(DateTime utcNow) {
            return this.Exit(utcNow, ReenterCooldown);
        }

        private EventCrowdTransition Exit(DateTime utcNow, TimeSpan cooldown) {
            this.Active = false;
            this.ActiveSince = DateTime.MinValue;
            this.lowSince = null;
            this.enterStreak = 0;
            this.cooldownUntil = utcNow.Add(cooldown);
            return EventCrowdTransition.Exited;
        }

        // オーナーの「イベントじゃない」で即座に通常へ戻す。
        // 誤検知を人が正した直後に同じ増え方で入り直さないよう、
        // クールダウンは通常 (10分) より長い30分にする。
        // Active でなければ何もしない。
        public static readonly TimeSpan OverrideCooldown = TimeSpan.FromMinutes(30);

        public EventCrowdTransition ForceExit(DateTime utcNow) {
            if (!this.Active) return EventCrowdTransition.None;
            return this.Exit(utcNow, OverrideCooldown);
        }

        // 増え方の起点: BaselineLag より前のサンプルの最小人数。
        // 該当がなければ最古のサンプル、それもなければ現在人数
        // (増えていない扱いになる)。
        private int Baseline(DateTime utcNow) {
            int best = int.MaxValue;
            foreach (var s in this.samples) {
                if (utcNow - s.Key >= BaselineLag && s.Value < best)
                    best = s.Value;
            }
            if (best != int.MaxValue) return best;
            return this.samples.Count > 0 ? this.samples[0].Value : 0;
        }

        // 場所フラグから振る舞いを決める。両方 true は設定ミス
        // として conflict=true を返し、安全側の Sit を優先する。
        public static EventCrowdPlaceMode ResolvePlaceMode(
                bool sitOnCrowd, bool joinOnCrowd, out bool conflict) {
            conflict = sitOnCrowd && joinOnCrowd;
            if (sitOnCrowd) return EventCrowdPlaceMode.Sit;
            if (joinOnCrowd) return EventCrowdPlaceMode.Join;
            return EventCrowdPlaceMode.None;
        }

        // はっちゃけモードの寄り先: 集まりの重心から
        // joinDistance (既定3m) の、自分側の点を返す。
        // 既にその距離以内にいたら null (寄る必要なし)。
        // 目標点の clearance (既定1.2m) 以内に他のアバターが
        // いたら、自分側へ1mずつ最大3回引いて空いた点を探し、
        // それでも空かなければ null (無理に割り込まない。
        // 子分Geminiの設計レビュー採用)。
        // 扱うのは座標の数字だけで、名前・UUIDは引数に取らない。
        public static (float X, float Y)? ChooseJoinTarget(
                (float X, float Y) me, (float X, float Y) centroid,
                IReadOnlyList<(float X, float Y)> others,
                float joinDistance = 3f, float clearance = 1.2f) {
            float dx = me.X - centroid.X;
            float dy = me.Y - centroid.Y;
            float dist = (float)Math.Sqrt(dx * dx + dy * dy);
            if (dist <= joinDistance) return null;
            float ux = dx / dist, uy = dy / dist;
            for (int step = 0; step <= 3; step++) {
                float d = joinDistance + step;
                if (d >= dist) return null;
                float tx = centroid.X + ux * d;
                float ty = centroid.Y + uy * d;
                bool blocked = false;
                foreach (var o in others) {
                    float ox = o.X - tx, oy = o.Y - ty;
                    if (ox * ox + oy * oy < clearance * clearance) {
                        blocked = true;
                        break;
                    }
                }
                if (!blocked) return (tx, ty);
            }
            return null;
        }

        // 端っこの椅子選び: 集まりの重心から一番遠い候補を選ぶ。
        // candidates は (自分からの距離, 重心からの距離) の列。
        // 自分から maxSelfDistance を超える候補は対象外。
        // 候補がなければ -1 (呼び出し側は通常の近い椅子か idle へ倒す)。
        public static int ChooseEdgeChair(
                IReadOnlyList<(float SelfDistance, float CentroidDistance)> candidates,
                float maxSelfDistance) {
            int best = -1;
            for (int i = 0; i < candidates.Count; i++) {
                var c = candidates[i];
                if (c.SelfDistance > maxSelfDistance) continue;
                if (best < 0
                        || c.CentroidDistance > candidates[best].CentroidDistance
                        || (c.CentroidDistance == candidates[best].CentroidDistance
                            && c.SelfDistance < candidates[best].SelfDistance)) {
                    best = i;
                }
            }
            return best;
        }
    }
}
