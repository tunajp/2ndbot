using System.Globalization;
using System.Text.RegularExpressions;
using LibreMetaverse.Messages.Linden;
using LibreMetaverse.StructuredData;

namespace SecondBot.Client {

    // SLの空の一言 (issue #155)。
    // 地球の天気ではなく、BOTが今いるリージョン／パーセルの環境情報
    // (EEP) から空の様子を大まかに分類し、近くの人との会話でたまに
    // 一言触れられるよう、システム指示へ固定文を足すための判定。
    //
    // 前提は issue #153 / PR #154 の診断で確認済み: リージョン／
    // パーセルとも環境情報を取得でき、地上トラックのキーフレームに
    // 雲・かすみ等の数値が入っている。ただし「今どのフレームか」の
    // 特定 (day cycle の位相とキーフレーム位置の対応) は実環境でしか
    // 確かめられないため、発動時は位相・フレーム名・数値・分類を
    // 診断ログ (sky remark:) に残して後から検証できる形にする。
    //
    // - 環境名・フレーム名はリージョン所有者が自由に付けられる外部
    //   文字列なので、システム指示へは引用しない。既知の英単語との
    //   一致で enum 分類に落とし、固定文だけを足す (子分Geminiの
    //   設計レビュー反映)。
    // - 数値と day cycle は範囲検証し、外れたものは使わない。
    // - 雨・雪は EEP では分からない (パーティクル演出) ので、
    //   降っているとは言わせない。
    // - 指示を出すのは全体で3時間に1回まで (記録はプロセス内のみ)。
    public static class SkyRemark {

        public enum SkyKind { Sunrise, Midday, Sunset, Night, Cloudy }

        public class SkyFrame {
            public double? Keyframe { get; set; }
            public string Name { get; set; } = "";
            public double? CloudShadow { get; set; }
            public double? HazeDensity { get; set; }
        }

        public class SkySnapshot {
            public string Scope { get; set; } = "";
            public string Region { get; set; } = "";
            public int DayLengthSeconds { get; set; }
            public int DayOffsetSeconds { get; set; }
            public List<SkyFrame> Frames { get; set; } = new List<SkyFrame>();
            public DateTime FetchedAtUtc { get; set; }
        }

        public class SkyReading {
            public SkyKind Kind { get; set; }
            public double Phase { get; set; }
            public SkyFrame Frame { get; set; } = new SkyFrame();
        }

        // 雲が多そうとみなす cloud_shadow の下限。実環境の値
        // (0.27 / 0.59 等) から置いた目安で、発動時の診断ログに
        // 実値を残して後から調整できるようにする。
        public const double CloudyCloudShadow = 0.5;

        // 環境情報から空のスナップショットを取り出す。取れない・
        // 範囲外の値しかない場合は null。
        public static SkySnapshot? Parse(string scope, string regionName,
                ExtEnvironmentMessage? message, DateTime utcNow) {
            var env = message?.Environment;
            if (message == null || !message.Success || env == null) return null;
            // day cycle は 1分〜7日の範囲だけ受け付ける。
            if (env.DayLength < 60 || env.DayLength > 7 * 86400) return null;
            if (env.DayOffset < -86400 || env.DayOffset > 7 * 86400) return null;
            if (env.DayCycle is not OSDMap cycle) return null;
            if (!cycle.TryGetValue("tracks", out OSD tracksOsd)
                    || tracksOsd is not OSDArray tracks || tracks.Count < 2) return null;
            // tracks[0]=水、tracks[1]=地上 (llReplaceEnvironment の
            // track_no と同じ並び)。
            if (tracks[1] is not OSDArray ground || ground.Count == 0) return null;
            var frames = new List<SkyFrame>();
            foreach (OSD item in ground.Take(32)) {
                if (item is not OSDMap map) continue;
                var frame = new SkyFrame {
                    Keyframe = NumberInRange(map, "key_keyframe", 0, 1),
                    Name = FrameName(map),
                    CloudShadow = NumberInRange(map, "cloud_shadow", 0, 2),
                    HazeDensity = NumberInRange(map, "haze_density", 0, 10),
                };
                frames.Add(frame);
            }
            if (frames.Count == 0) return null;
            return new SkySnapshot {
                Scope = scope,
                Region = regionName ?? "",
                DayLengthSeconds = env.DayLength,
                DayOffsetSeconds = env.DayOffset,
                Frames = frames,
                FetchedAtUtc = utcNow,
            };
        }

        static string FrameName(OSDMap map) {
            foreach (string key in new[] { "key_name", "name" }) {
                if (map.TryGetValue(key, out OSD value) && value.Type == OSDType.String) {
                    string name = value.AsString() ?? "";
                    return name.Length > 128 ? name.Substring(0, 128) : name;
                }
            }
            return "";
        }

        static double? NumberInRange(OSDMap map, string key, double min, double max) {
            if (!map.TryGetValue(key, out OSD value)) return null;
            if (value.Type != OSDType.Real && value.Type != OSDType.Integer) return null;
            double number = value.AsReal();
            if (double.IsNaN(number) || double.IsInfinity(number)) return null;
            return number >= min && number <= max ? number : null;
        }

        // day cycle の位相 (0〜1)。day_offset は「現在時刻に足してから
        // 環境時刻を計算する」値 (llGetDayOffset の説明) なので、
        // (UTC epoch + offset) を day_length で割った余りを使う。
        public static double Phase(DateTime utcNow, int dayLengthSeconds, int dayOffsetSeconds) {
            long epoch = new DateTimeOffset(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc))
                .ToUnixTimeSeconds();
            long shifted = epoch + dayOffsetSeconds;
            long rest = shifted % dayLengthSeconds;
            if (rest < 0) rest += dayLengthSeconds;
            return (double)rest / dayLengthSeconds;
        }

        // 今の空の様子を分類する。キーフレーム位置が分かるフレームが
        // 無い、または分類できない場合は null (無理に言わない)。
        public static SkyReading? Classify(SkySnapshot? snapshot, DateTime utcNow) {
            if (snapshot == null) return null;
            var positioned = snapshot.Frames.Where(f => f.Keyframe != null).ToList();
            if (positioned.Count == 0) return null;
            double phase = Phase(utcNow, snapshot.DayLengthSeconds, snapshot.DayOffsetSeconds);
            SkyFrame nearest = positioned
                .OrderBy(f => CircularDistance(phase, f.Keyframe!.Value))
                .First();
            SkyKind? kind = KindFromName(nearest.Name)
                ?? (nearest.CloudShadow is double cloud && cloud >= CloudyCloudShadow
                    ? SkyKind.Cloudy : null);
            if (kind == null) return null;
            return new SkyReading { Kind = kind.Value, Phase = phase, Frame = nearest };
        }

        static double CircularDistance(double a, double b) {
            double diff = Math.Abs(a - b) % 1.0;
            return Math.Min(diff, 1.0 - diff);
        }

        // フレーム名の既知の英単語から分類する。単語境界で一致する
        // ものだけを使い、名前そのものは返さない。
        internal static SkyKind? KindFromName(string? name) {
            if (string.IsNullOrEmpty(name)) return null;
            string lower = name.ToLowerInvariant();
            if (HasWord(lower, "sunset") || HasWord(lower, "dusk")) return SkyKind.Sunset;
            if (HasWord(lower, "sunrise") || HasWord(lower, "dawn")) return SkyKind.Sunrise;
            if (HasWord(lower, "midday") || HasWord(lower, "noon")) return SkyKind.Midday;
            if (HasWord(lower, "midnight") || HasWord(lower, "night")) return SkyKind.Night;
            if (HasWord(lower, "cloudy") || HasWord(lower, "overcast")) return SkyKind.Cloudy;
            return null;
        }

        static bool HasWord(string lowerName, string word) {
            return Regex.IsMatch(lowerName, @"(?<![a-z])" + word + @"(?![a-z])");
        }

        // 診断ログ用の1行。フレーム名は空白・= を潰して短く切る
        // (EnvironmentDiagnostics.SafeName と同じ扱い)。
        public static string Diagnostic(SkySnapshot snapshot, SkyReading reading, string channel) {
            string cloud = reading.Frame.CloudShadow is double c
                ? c.ToString("0.###", CultureInfo.InvariantCulture) : "-";
            string haze = reading.Frame.HazeDensity is double h
                ? h.ToString("0.###", CultureInfo.InvariantCulture) : "-";
            string keyframe = reading.Frame.Keyframe is double k
                ? k.ToString("0.###", CultureInfo.InvariantCulture) : "-";
            return "sky remark: kind=" + reading.Kind.ToString().ToLowerInvariant()
                + " phase=" + reading.Phase.ToString("0.###", CultureInfo.InvariantCulture)
                + " keyframe=" + keyframe
                + " frame=" + EnvironmentDiagnostics.SafeName(reading.Frame.Name)
                + " cloud_shadow=" + cloud
                + " haze_density=" + haze
                + " scope=" + snapshot.Scope
                + " region=" + EnvironmentDiagnostics.SafeName(snapshot.Region)
                + " channel=" + channel;
        }

        // 空へ一言触れるための固定のシステム指示。外部文字列は含めない。
        public static string Instruction(SkyKind kind) {
            string sky = kind switch {
                SkyKind.Sunrise => "朝焼けの空",
                SkyKind.Midday => "昼の明るい空",
                SkyKind.Sunset => "夕焼けの空",
                SkyKind.Night => "夜の空",
                _ => "雲の多そうな空",
            };
            return "\n今いる場所の空は" + sky + "の様子です。会話の流れで自然なら、"
                + "返答のどこかで空の様子に一言だけ触れてください（相手の言語で）。"
                + "話題が合わないときは無理に入れず、聞かれたことへの答えや重要な内容を"
                + "省略しないでください。雨や雪が降っているとは言わないでください。";
        }
    }

    // 空の一言を出す間隔の判定 (全体で3時間に1回まで)。
    public class SkyRemarkGate {
        public static readonly TimeSpan Cooldown = TimeSpan.FromHours(3);

        private readonly object gate = new object();
        private DateTime? lastInstructionAtUtc;

        // 今の返答に空の一言の指示を足してよいか。足してよい場合は
        // クールダウンをここで消費し、分類結果を返す。
        public SkyRemark.SkyReading? TryInstruction(
                SkyRemark.SkySnapshot? snapshot, DateTime utcNow) {
            var reading = SkyRemark.Classify(snapshot, utcNow);
            if (reading == null) return null;
            lock (this.gate) {
                if (this.lastInstructionAtUtc is DateTime last
                        && utcNow - last < Cooldown) return null;
                this.lastInstructionAtUtc = utcNow;
            }
            return reading;
        }
    }
}
