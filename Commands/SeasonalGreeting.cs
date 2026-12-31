namespace SecondBot.Client {

    // 季節・行事の挨拶 (issue #142)。
    // クリスマスや正月など固定日の行事の日だけ、挨拶の流れで自然に
    // 一言添えるよう、システム指示へ固定文を足すための判定。
    //
    // - 同じ相手にはその行事で1回だけ。記録は salt 付きハッシュで
    //   runtime-state へ保存し再起動でも繰り返さない。年が変わったら
    //   消す (ボイスは話者を分けられないため
    //   呼び出し側で全体共通のキーを使う)。
    // - 相手の発言はシステム指示へ引用しない。固定文だけを足すので
    //   プロンプトインジェクションの面は増えない。
    // - 指示には、既に言った会話では繰り返さない・話題が合わないときは
    //   無理に入れない・答えを省略しないことを明記する。
    public class SeasonalGreeting {
        public class SeasonalEvent {
            public string Key { get; }
            public string Label { get; }
            public string Greeting { get; }
            public SeasonalEvent(string key, string label, string greeting) {
                this.Key = key;
                this.Label = label;
                this.Greeting = greeting;
            }
        }

        private readonly object gate = new object();
        private readonly HashSet<string> greeted = new HashSet<string>();
        private int greetedYear;
        private readonly RuntimeStateStore? runtimeState;

        public SeasonalGreeting(RuntimeStateStore? runtimeState = null) {
            this.runtimeState = runtimeState;
            if (runtimeState != null) {
                var saved = runtimeState.Snapshot();
                this.greetedYear = saved.SeasonalYear;
                foreach (string key in saved.SeasonalGreeted)
                    this.greeted.Add(key);
            }
        }

        // 日本時間の固定日の行事だけを対象にする (年で日付が動く
        // 節分や祝日は、違う日に挨拶してしまわないよう含めない)。
        public static SeasonalEvent? EventOnJst(DateTime jst) {
            return (jst.Month, jst.Day) switch {
                (1, 1) => new SeasonalEvent("new-year", "元日", "あけましておめでとう"),
                (1, 2) or (1, 3) => new SeasonalEvent("new-year", "正月", "あけましておめでとう"),
                (2, 14) => new SeasonalEvent("valentine", "バレンタインデー", "ハッピーバレンタイン"),
                (3, 3) => new SeasonalEvent("hinamatsuri", "ひな祭り", "今日はひな祭りだね"),
                (3, 14) => new SeasonalEvent("white-day", "ホワイトデー", "今日はホワイトデーだね"),
                (5, 5) => new SeasonalEvent("childrens-day", "こどもの日", "今日はこどもの日だね"),
                (7, 7) => new SeasonalEvent("tanabata", "七夕", "今日は七夕だね"),
                (10, 31) => new SeasonalEvent("halloween", "ハロウィン", "ハッピーハロウィン"),
                (12, 24) => new SeasonalEvent("christmas-eve", "クリスマスイブ", "メリークリスマス"),
                (12, 25) => new SeasonalEvent("christmas", "クリスマス", "メリークリスマス"),
                (12, 31) => new SeasonalEvent("new-years-eve", "大晦日", "よいお年を"),
                _ => null,
            };
        }

        // 今の返答に行事の挨拶の指示を足してよいか。
        // 足してよい場合は「この相手にはこの行事で挨拶済み」として
        // ここで記録し、行事を返す。足さない場合は null。
        public SeasonalEvent? TryInstruction(DateTime utcNow, string personKey) {
            DateTime jst = utcNow.AddHours(9);
            SeasonalEvent? seasonalEvent = EventOnJst(jst);
            if (seasonalEvent == null) return null;
            lock (this.gate) {
                if (this.greetedYear != jst.Year) {
                    this.greeted.Clear();
                    this.greetedYear = jst.Year;
                }
                string key = this.runtimeState != null
                    ? seasonalEvent.Key + ":"
                        + this.runtimeState.HashKey(personKey)
                    : seasonalEvent.Key + ":" + personKey;
                if (!this.greeted.Add(key)) return null;
                if (this.runtimeState != null) {
                    var snapshot = this.greeted.ToList();
                    int year = this.greetedYear;
                    this.runtimeState.Update(d => {
                        d.SeasonalYear = year;
                        d.SeasonalGreeted = snapshot;
                    });
                }
            }
            return seasonalEvent;
        }

        // 行事の挨拶を添えるための固定のシステム指示。発言内容は含めない。
        public static string Instruction(SeasonalEvent seasonalEvent) {
            return "\n今日は日本では" + seasonalEvent.Label + "です。挨拶の流れなら、返答のどこかで「"
            + seasonalEvent.Greeting + "」のような季節・行事の挨拶を、相手の言語で自然に1回だけ"
            + "添えてください。既にこの会話で言っていたり、話題が合わなかったりするときは"
            + "無理に入れず、聞かれたことへの答えや重要な内容を省略しないでください。";
        }
    }
}
