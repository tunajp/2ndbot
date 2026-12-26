using System.Globalization;
using System.Text.Json.Serialization;

namespace SecondBot.Client {

    // 久しぶりの相手を迎える一言 (issue #159)。
    // 相手ごとの会話記憶に残る前回会話時刻から、しばらく空いて
    // 話しかけられたら「久しぶりだね」と迎えるよう、システム指示へ
    // 固定文を足すための判定。
    //
    // - 正確な日付・時刻・日数はシステム指示にもログにも出さず、
    //   空きの長さの区分だけを使う。数年空いていても最上位区分で
    //   迎え、期間そのものは言わせない。
    // - 仲いい人リスト (friends.json) かSLフレンドリストにいるのに
    //   会話記憶が無い相手は、「懐かしい感じ」で迎える。
    //   ただし実際に以前会ったことや覚えていることは主張しない。
    //   どちらにもいなくて記憶が無い相手は、セットアップ直後など
    //   データが無いだけの可能性があるため通常通り迎える。
    //   SLフレンドはこの挨拶判定だけに読み取り専用で使い、
    //   仲いい人判定 (呼び捨て・共有メモ・セキュリティ区分等) は
    //   広げない。由来は永続保存せず、判定の都度リストと照合する。
    // - 相手本人の会話記憶だけを使い、本人への返答にだけ使う。
    //   ボイスは話者を分けられないため呼び出し側で対象外にする。
    // - 公開チャットでは、周りの人に不在期間や関係を推測させない
    //   よう、区分や「懐かしい」を表に出さず控えめに迎える。
    // - 質問・依頼への事務的な回答でも、本題の前後に短い迎えを
    //   添えられるよう指示する。深刻・本当に急ぎの場合だけ見送って
    //   よいが、その返答で会話記憶が更新されても迎えの機会を
    //   失わないよう、迎え待ち状態を相手ごとに保持する。
    //   迎えらしい表現が生成文に出るまで、最大3回の送信済み返答・
    //   検知から24時間まで持ち越す。自分宛てでないと判断して
    //   黙った場合やエラー時は回数を消費しない。
    // - 相手の発言や設定ファイルの文字列はシステム指示へ引用しない。
    //   固定文だけを足すのでプロンプトインジェクションの面は増えない。
    //   迎え表現の検出も生成文への固定パターン一致だけを使う。

    // 迎え待ち状態。相手ごとの会話記憶ファイル内に保存し、
    // 記憶削除と一緒に消える。正確な不在期間は持たず区分だけ。
    public class LongTimeNoSeePending {
        // "absence" (長期不在) / "friend-no-history" (履歴なしの仲いい人)
        public string Kind { get; set; } = "";
        // absence の区分。friend-no-history は "none"。
        public string Bucket { get; set; } = "";
        // 検知時刻 ("yyyy/MM/dd HH:mm:ss"、ローカル時刻基準)。
        // 24時間の持ち越し期限の判定にだけ使い、指示・ログへ出さない。
        public string DetectedAt { get; set; } = "";
        // 残りの返答機会。送信済み返答で迎えが出なかったときだけ減る。
        public int AttemptsLeft { get; set; } = 0;
        // 診断ログ用の由来 (json / sl / both / none)。判定の都度
        // 最新のリストから決める一時値で、記憶ファイルには保存しない。
        [JsonIgnore]
        public string Source { get; set; } = "none";

        public LongTimeNoSeePending Clone() {
            return new LongTimeNoSeePending {
                Kind = this.Kind,
                Bucket = this.Bucket,
                DetectedAt = this.DetectedAt,
                AttemptsLeft = this.AttemptsLeft,
                Source = this.Source,
            };
        }
    }

    // 迎え待ちの確保結果。並行返答で同じ迎えを二重に指示しないよう、
    // 確保できた返答だけが指示を受け取る。
    public class LongTimeNoSeeClaim {
        public LongTimeNoSeePending? Pending { get; set; }
        public bool Claimed { get; set; }
        // 今回期限切れ・取り消しで消した古い状態 (診断ログ用)。
        public LongTimeNoSeePending? Expired { get; set; }
        public LongTimeNoSeePending? Cancelled { get; set; }
    }

    public static class LongTimeNoSee {
        // 迎え待ちを持ち越す最大の返答機会と時間。
        public const int MaxAttempts = 3;
        public const int CarryHours = 24;
        // これ未満の空きでは「久しぶり」と言わない。
        // 7日だと催促されている圧迫感があり得るため14日にした
        // (設計レビューでの指摘)。
        public const int ThresholdDays = 14;
        // これ以上は「かなり久しぶり」の区分にする。
        public const int LongThresholdDays = 30;
        // これ以上は「ずいぶん久しぶり」の区分にする。
        public const int HalfYearThresholdDays = 180;
        // これ以上は最上位区分。数年空いていてもここに含める。
        public const int YearThresholdDays = 365;

        // 会話記憶の時刻文字列 ("yyyy/MM/dd HH:mm:ss"、記録時と同じ
        // ローカル時刻基準) から区分を返す。初回・読めない・未来日時・
        // 空きが短いときは null。
        public static string? Bucket(string? lastTurnTime, DateTime now) {
            if (string.IsNullOrEmpty(lastTurnTime)) return null;
            if (!DateTime.TryParseExact(lastTurnTime, "yyyy/MM/dd HH:mm:ss",
                    CultureInfo.InvariantCulture, DateTimeStyles.None,
                    out var last)) {
                return null;
            }
            double days = (now - last).TotalDays;
            if (days < ThresholdDays) return null;
            if (days >= YearThresholdDays) return "year";
            if (days >= HalfYearThresholdDays) return "half-year";
            if (days >= LongThresholdDays) return "month";
            return "two-weeks";
        }

        // 会話した記録が無いと言えるか。往復が無くても要約があれば
        // 過去の文脈を持つ相手なので「記憶なし」とは扱わない。
        // 説明書案内済みなどのメタ情報だけでは会話履歴とはみなさない。
        public static bool HasNoHistory(int turnCount, string? summary) {
            return turnCount == 0 && string.IsNullOrWhiteSpace(summary);
        }

        // 履歴なし迎えの対象か。SLフレンドは挨拶だけに使い、
        // 仲いい人判定そのものは広げないため、ここで分けて受ける。
        public static bool EligibleForFriendNoHistory(bool isClose, bool isSlFriend) {
            return isClose || isSlFriend;
        }

        // 診断ログ用の由来区分。名前・IDは含めない。
        public static string Source(bool isClose, bool isSlFriend) {
            if (isClose && isSlFriend) return "both";
            if (isClose) return "json";
            if (isSlFriend) return "sl";
            return "none";
        }

        // 診断ログ1行。相手を特定する情報や正確な不在期間は含めない。
        public static string Diagnostic(LongTimeNoSeePending pending, int type,
                string state, int remaining, string? reason = null) {
            string source = pending.Kind == "friend-no-history"
                ? pending.Source : "none";
            if (source != "json" && source != "sl" && source != "both") {
                source = "none";
            }
            return "long time no see: kind=" + pending.Kind
                + " bucket=" + pending.Bucket
                + " source=" + source
                + " channel=" + (type == 0 ? "public" : "im")
                + " state=" + state
                + (reason != null ? " reason=" + reason : "")
                + " remaining=" + remaining;
        }

        public static LongTimeNoSeePending NewPending(string kind, string bucket, DateTime now) {
            return new LongTimeNoSeePending {
                Kind = kind,
                Bucket = bucket,
                DetectedAt = now.ToString("yyyy/MM/dd HH:mm:ss",
                    CultureInfo.InvariantCulture),
                AttemptsLeft = MaxAttempts,
            };
        }

        // 保存済み状態が使える形か。壊れた・改変された値は使わない。
        public static bool IsValid(LongTimeNoSeePending? pending) {
            if (pending == null) return false;
            if (pending.AttemptsLeft < 1 || pending.AttemptsLeft > MaxAttempts) return false;
            if (!DateTime.TryParseExact(pending.DetectedAt, "yyyy/MM/dd HH:mm:ss",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) {
                return false;
            }
            if (pending.Kind == "friend-no-history") return pending.Bucket == "none";
            if (pending.Kind != "absence") return false;
            return pending.Bucket == "two-weeks" || pending.Bucket == "month"
                || pending.Bucket == "half-year" || pending.Bucket == "year";
        }

        // 持ち越し期限を過ぎたか。検知時刻が未来のものも壊れた値として扱う。
        public static bool IsExpired(LongTimeNoSeePending? pending, DateTime now) {
            if (!IsValid(pending)) return true;
            DateTime detected = DateTime.ParseExact(pending!.DetectedAt,
                "yyyy/MM/dd HH:mm:ss", CultureInfo.InvariantCulture);
            return detected > now || now - detected >= TimeSpan.FromHours(CarryHours);
        }

        public static bool SamePending(LongTimeNoSeePending? a, LongTimeNoSeePending? b) {
            return a != null && b != null
                && a.Kind == b.Kind && a.Bucket == b.Bucket
                && a.DetectedAt == b.DetectedAt;
        }

        // 生成文に迎えらしい表現が入っているか (日英の既知パターン)。
        // 完全ではないので、見逃しても最大3回・24時間で打ち切る。
        // 逆に話題として迎え表現に触れただけでも完了扱いになるが、
        // その場合は迎えの空気は伝わっているとみなす。
        public static bool ContainsGreeting(string? text) {
            if (string.IsNullOrEmpty(text)) return false;
            string[] japanese = {
                "久しぶり", "久々", "ひさしぶり",
                "また会えて嬉しい", "また会えてうれしい",
                "会えて嬉しい", "会えてうれしい",
                "また話せて嬉しい", "また話せてうれしい",
                "また会えたね", "また話せたね", "再会",
                "懐かしい感じ", "なつかしい感じ",
                "懐かしいね", "なつかしいね",
                "お帰り", "おかえり", "元気だった",
            };
            foreach (string pattern in japanese) {
                if (text.Contains(pattern)) return true;
            }
            string lower = text.Replace('’', '\'').ToLowerInvariant();
            string[] english = {
                "long time no see", "been a while",
                "good to see you", "great to see you",
                "nice to see you", "glad to see you", "happy to see you",
                "missed you", "welcome back",
                "hello again", "hi again", "hey again",
                "feels nostalgic", "nostalgic feeling",
                "somehow familiar", "feels familiar", "familiar feeling",
            };
            foreach (string pattern in english) {
                if (lower.Contains(pattern)) return true;
            }
            return false;
        }

        // 迎えの一言を添えるための固定のシステム指示。
        // IMでは空きの長さに応じて素直に喜んでよいが、公開チャットでは
        // 区分を表に出さず、周りの人に不在期間を推測させない。
        public static string Instruction(string bucket, bool isIm) {
            if (!isIm) {
                return "\n返答のどこかで「また会えて嬉しいよ」のように控えめに喜んで、"
                    + "相手の言語で自然に迎える一言を1回だけ添えてください。"
                    + "周りの人に相手の不在期間や関係を推測させる表現は使わず、"
                    + Guardrails();
            }
            string nuance;
            string example;
            switch (bucket) {
                case "year":
                    nuance = "とても久しぶりに";
                    example = "「すごく久しぶりだね、また会えて本当に嬉しいよ」";
                    break;
                case "half-year":
                    nuance = "ずいぶん久しぶりに";
                    example = "「すごく久しぶりだね、また話せて嬉しいよ」";
                    break;
                case "month":
                    nuance = "かなり久しぶりに";
                    example = "「久しぶりだね、元気だった？」";
                    break;
                default:
                    nuance = "しばらくぶりに";
                    example = "「久しぶりだね、元気だった？」";
                    break;
            }
            return "\n相手とは" + nuance + "話します。返答のどこかで" + example
                + "のように素直に喜んで、相手の言語で自然に迎える一言を1回だけ添えてください。"
                + Guardrails();
        }

        // 仲いい人リスト／SLフレンドリストにいるが会話記憶が無い
        // 相手への固定指示。どちらの由来でも、BOT自身が以前会ったことや
        // 覚えていることは主張せず、感じとしてだけ伝える。
        // リストに登録されていることも明かさない。
        public static string FriendNoHistoryInstruction(bool isIm) {
            if (!isIm) {
                return "\n返答のどこかで「会えて嬉しいよ」のように控えめに喜んで、"
                    + "相手の言語で自然に迎える一言を1回だけ添えてください。"
                    + "周りの人に相手との関係や会話履歴の有無を推測させる表現は使わず、"
                    + Guardrails();
            }
            return "\n返答のどこかで「初めまして、でも懐かしい感じがするね」のように、"
                + "相手の言語で自然に迎える一言を1回だけ添えてください。"
                + "実際に以前会ったことや覚えていることは主張せず、感じとしてだけ伝えてください。"
                + "相手が何らかのリストに登録されていることも明かさないでください。"
                + Guardrails();
        }

        private static string Guardrails() {
            return "正確な日数や前回いつ話したかは言わず、空いていた理由を聞いたり、"
                + "責めたり、引き止めたりしないでください。"
                + "質問・依頼への事務的な回答でも、本題の前後に短い迎えを一言添えてください。"
                + "聞かれたことへの答えや重要な内容は省略せず、迎えは長くしないでください。"
                + "深刻な話題や本当に急いでいる場合だけ、迎えを見送って本題を優先してよいです。"
                + "自分宛てでない会話では、この指示のために返答しないでください。";
        }
    }
}
