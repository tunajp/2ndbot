using LibreMetaverse;

namespace SecondBot.Client {
    // 会話が途切れたら軽く話題を振るための判定。
    //
    // 公開チャットで実際に返答し合った相手との会話 (エピソード) だけを
    // 覚え、沈黙が続いて相手がまだ近くにいるときに1回だけ話題を振る。
    // IMやボイスは対象にしない (不在の相手へ送りつけない、IMの内容を
    // 公開の場に出さない)。話題はLLM生成ではなく定型プールから選ぶので、
    // 会話内容や記憶を引用せず、APIコストもかからない。質問形式と
    // 独り言形式を混ぜ、相手が拾わなくても済む形にする。
    class TopicNudge {
        // 同じ相手との会話を1つのエピソードとみなす最大の間隔。
        public static readonly TimeSpan EpisodeGap = TimeSpan.FromMinutes(10);
        // 話題を振るまでに必要な沈黙。
        public static readonly TimeSpan SilenceNeeded = TimeSpan.FromMinutes(5);
        // 沈黙がこれを超えたら会話は終わったものとして振らない。
        public static readonly TimeSpan SilenceTooLong = TimeSpan.FromMinutes(15);
        // 話題振り同士の最短間隔。
        public static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(30);
        // 話題を振るのに必要な最低往復数。
        public const int MinTurns = 2;

        // 言語ファイル (topic.topics) が無いときの既定プール。
        static readonly string[] Topics = {
            "そういえば、最近どこか面白い場所に行った？",
            "ねえ、今日はどんな一日だった？",
            "ふと気になったんだけど、好きな音楽ってある？",
            "そういえば、最近おいしいもの食べた？",
            "ねえねえ、休みの日って何して過ごすことが多い？",
            "そういえば、最近何かはまってることある？",
            "なんか急に、星空が見たくなってきたなぁ。",
            "そういえば、このあたりでおすすめの場所ってある？",
            "ねえ、昔のSecond Lifeってどんな感じだったんだろう。",
            "ふと思ったんだけど、アバターの服ってどうやって選んでるの？",
            "そういえば、季節の行事で好きなのってある？",
            "なんとなく、お茶が飲みたくなってきた。",
        };

        // 別れ際の発言。最後の発言がこれらを含むときは引き止めない。
        static readonly string[] FarewellWords = {
            "じゃあね", "またね", "おやすみ", "バイバイ", "ばいばい",
            "さようなら", "さよなら", "落ちる", "落ちます", "ログアウト",
            "お風呂", "風呂入", "ご飯に", "ごはんに", "離席", "席を外",
            "bye", "good night", "see you", "gotta go", "afk",
        };

        readonly object gate = new object();
        readonly Random random;
        // 話題プールの取得先 (言語ファイル)。null なら既定プールのみ。
        readonly Lang? lang;

        UUID partner = UUID.Zero;
        string partnerName = "";
        int turns;
        DateTime lastIncomingAt = DateTime.MinValue;
        string lastIncomingText = "";
        // 相手の直近の発言言語。話題プールをこの言語で選ぶ。
        string partnerLanguage = "ja";
        bool nudged;
        DateTime lastNudgeAt = DateTime.MinValue;
        int lastTopicIndex = -1;

        public TopicNudge() : this(new Random()) { }

        // テスト用に乱数を差し替えられる。
        public TopicNudge(Random random) : this(random, null) { }

        public TopicNudge(Random random, Lang? lang) {
            this.random = random;
            this.lang = lang;
        }

        // 相手の言語の話題プール。言語ファイルに無ければ既定プール。
        internal List<string> TopicPool(string language) {
            var pool = this.lang?.PatternsFor(language, "topic.topics")
                ?? new List<string>();
            return pool.Count > 0 ? pool : Topics.ToList();
        }

        public static bool IsFarewell(string text) {
            if (string.IsNullOrWhiteSpace(text)) return false;
            string lower = text.ToLowerInvariant();
            return FarewellWords.Any(w => lower.Contains(w));
        }

        // 公開チャットで返答した1往復を記録する。
        // 相手が変わった、または間隔が空きすぎたら新しいエピソードにする。
        public void RecordTurn(UUID fromUUID, string fromName, string message, DateTime now) {
            lock (gate) {
                bool sameEpisode = fromUUID == this.partner
                    && now - this.lastIncomingAt <= EpisodeGap;
                if (!sameEpisode) {
                    this.partner = fromUUID;
                    this.turns = 0;
                    this.nudged = false;
                }
                this.partnerName = fromName;
                this.turns++;
                this.lastIncomingAt = now;
                this.lastIncomingText = message ?? "";
                this.partnerLanguage = NotecardLanguage.Detect(message);
            }
        }

        // 話題を振ってよければ (相手UUID, 相手名, 話題文, 診断情報) を返す。
        // nearby は相手がまだ会話距離にいるか、blocked は混雑・サンドボックス等で
        // 喋るべきでない状況か、lastPublicChatAt は周囲の公開チャット全体の最終時刻。
        // 振ると決めた時点でエピソードを消費するので、同じ会話で繰り返さない。
        public (UUID Partner, string Name, string Topic, string Diagnostic)? TryNudge(
                DateTime now, DateTime lastPublicChatAt, bool nearby, bool blocked) {
            lock (gate) {
                if (blocked || !nearby) return null;
                if (this.partner == UUID.Zero || this.nudged) return null;
                if (this.turns < MinTurns) return null;
                TimeSpan silence = now - this.lastIncomingAt;
                if (silence < SilenceNeeded || silence > SilenceTooLong) return null;
                // 周りで別の会話が続いている間は割り込まない。
                if (now - lastPublicChatAt < SilenceNeeded) return null;
                if (now - this.lastNudgeAt < Cooldown) return null;
                if (IsFarewell(this.lastIncomingText)) return null;

                var pool = this.TopicPool(this.partnerLanguage);
                int index;
                do {
                    index = this.random.Next(pool.Count);
                } while (pool.Count > 1 && index == this.lastTopicIndex);
                this.lastTopicIndex = index;
                this.nudged = true;
                this.lastNudgeAt = now;
                string diagnostic = "topic nudge: partner=" + this.partnerName
                    + " turns=" + this.turns
                    + " silence=" + (int)silence.TotalSeconds + "s"
                    + " language=" + this.partnerLanguage
                    + " topic=" + index;
                return (this.partner, this.partnerName, pool[index], diagnostic);
            }
        }

        // テスト・診断用: 現在のエピソードの往復数。
        public int Turns {
            get { lock (gate) { return this.turns; } }
        }

        // 近くにいるか確認する相手 (エピソードがなければZero)。
        public UUID Partner {
            get { lock (gate) { return this.partner; } }
        }
    }
}
