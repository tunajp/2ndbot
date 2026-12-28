using System.Text.RegularExpressions;

namespace SecondBot.Client {
    // タグ漏れの受け皿。LLMが「座るね」と返答しながら意図タグを
    // 出さなかった実地事例 (2026-12-27) への対策で、タグが無い
    // 場合だけ、決定的パターンで座る系意図へ倒す。
    // 呼び出し側は指名・IMなど宛先が成立した発言に限ること
    // (周囲の他人同士の会話を拾わないため)。
    // 倒した先でも権限表・クールダウン・L2確認・候補選択という
    // 従来の検証をすべて通る。ここは入口の補完にすぎない。
    internal static class SitIntentFallback {
        internal sealed record Result(string? Kind, string Reason);

        private static readonly Regex sitExpression = new(
            @"座って|座ろう|座ら|座れない|座れる|座ってほしい|座ってくれ|座ってください|座りなさい|座ってみて"
            + @"|\bsit\b|\btake a seat\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex positionOrSeat = new(
            @"隣|横|近く|そば|手前|右隣|左隣|右の|左の|その|あの|あれ|これ|そこ|椅子|ソファ|ベンチ|スツール|席"
            + @"|\bchair\b|\bsofa\b|\bbench\b|\bstool\b|\bnext to me\b|\bbeside me\b|\bnear me\b|\bon my (right|left)\b|\bthat (chair|sofa|bench|seat)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex restExpression = new(
            @"休もう|休憩|疲れ|一緒に座ろう|座ろうか|\brest\b|\bsit down with me\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        // 否定・過去・引用・仮定・他者への誘いは拾わない。
        private static readonly Regex excluded = new(
            @"座らない|座らなく|座るな|座っちゃだめ|座ってはだめ|座らないで|座らんで"
            + @"|座った|座ってた|座っていた|座ってくれた"
            + @"|もし|だったら座|たら座って|「|『"
            + @"|(さん|ちゃん|くん|君|彼|彼女|みんな|あなた|あんた)に?座って"
            + @"|\b(don't|do not|never) sit\b|\bsat\b|\bif\b[^.]*\bsit\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // 戻り値 Kind が null で Reason が "none" 以外なら、
        // 座る系らしいのに倒せなかった (診断ログ用)。
        internal static Result Classify(string message, IReadOnlyList<string> botNames) {
            string text = BotAddressing.StripLeadingName(message, botNames);
            if (!sitExpression.IsMatch(text)) return new Result(null, "none");
            if (excluded.IsMatch(text)) return new Result(null, "excluded");
            // 位置・席の指定があれば候補選択のある sitCommand へ。
            // 「ボクの横の椅子」「右隣の椅子に座れない？」等。
            if (positionOrSeat.IsMatch(text)) return new Result("sitCommand", "position-sit");
            if (restExpression.IsMatch(text)) return new Result("rest", "rest-sit");
            return new Result("sit_chair", "plain-sit");
        }

        // 誤タグ訂正。位置・席の指定がある発言に rest / sit_chair
        // (どちらも L1) のタグが付いたら、候補選択のある sitCommand
        // (L2) へ一方向にだけ寄せる。逆方向 (L2→L1) の格下げは
        // しない。寄せた先でも権限表・L2確認・候補選択・実行時
        // 再検証をすべて通るため、確認や権限の素通りにはならない。
        // 否定・過去・引用・仮定・他者宛ては Classify の除外で弾く。
        // 通常の「座って休もう」「一緒に座ろう」は位置指定が無いので
        // rest のまま変わらない。
        internal static string CorrectKind(string? currentKind, string message,
                IReadOnlyList<string> botNames, out string reason) {
            reason = "none";
            if (currentKind is not ("rest" or "sit_chair"))
                return currentKind ?? "";
            var classified = Classify(message, botNames);
            if (classified.Kind != "sitCommand") return currentKind;
            reason = "position-specified";
            return "sitCommand";
        }

        // 座る表現は無いが席・方向の言葉だけある発言か
        // (「右の椅子がいいな」)。一般発言では実行せず、診断ログ
        // reason=no-sit-expression の材料にだけ使う。明確化待ち中の
        // 答えとして拾うのは SitClarification 側。
        internal static bool HasSeatOrDirection(string message) {
            string text = (message ?? "").Trim();
            return text.Length is > 0 and <= 40
                && !sitExpression.IsMatch(text)
                && !excluded.IsMatch(text)
                && positionOrSeat.IsMatch(text);
        }
    }

    // 立つ/降りるのタグ漏れ受け皿。実地事例 (2026-12-28):
    // 「立川君立って」に返事「立つねー！」だけ出て意図ログ自体が
    // 無く、ダンスパッドから降りなかった。宛先成立時 (指名・IM)
    // に限り決定的に stand (L1) へ倒す。倒した先でも権限表・
    // クールダウンを通り、実行は standCommand (姿勢保持解除+
    // StandupCommand) を通る。
    internal static class StandIntentFallback {
        internal sealed record Result(string? Kind, string Reason);

        private static readonly Regex standExpression = new(
            @"立って(?!る|い)|立ち上がって|立とうか|立ってほしい|立ってくれ|立ってください|立ちなさい"
            + @"|降りて(?!る|い)|降りようか|降りてほしい|降りてくれ|降りてください"
            + @"|\bstand up\b|\bget up\b|\bget off\b|\bstand please\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        // 否定・過去・引用・仮定・他者への誘いは拾わない。
        private static readonly Regex excluded = new(
            @"立たない|立たなく|立つな|立っちゃだめ|立ってはだめ|立たないで"
            + @"|降りない|降りなく|降りるな|降りちゃだめ|降りないで"
            + @"|立った|立ってた|立っていた|立ってくれた|降りた|降りてた|降りていた|降りてくれた"
            + @"|もし|だったら立|たら立って|たら降りて|「|『"
            + @"|(さん|ちゃん|くん|君|彼|彼女|みんな|あなた|あんた)に?(立って|降りて)"
            + @"|\b(don't|do not|never) (stand|get up|get off)\b|\bstood\b|\bgot (up|off)\b|\bif\b[^.]*\b(stand|get up)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        internal static Result Classify(string message, IReadOnlyList<string> botNames) {
            string text = BotAddressing.StripLeadingName(message, botNames);
            if (!standExpression.IsMatch(text)) return new Result(null, "none");
            if (excluded.IsMatch(text)) return new Result(null, "excluded");
            return new Result("stand", "stand-request");
        }
    }

    // 話題リンクのタグ漏れ受け皿。旧コマンドは呼び名直後の
    // 定型キーワードしか拾えず、「『タイトル』リンク出せる？」
    // のような文中の言い回しや「内容知りたいな」「さっきの
    // 話題」が漏れた (2026-12-27実地事例)。宛先が成立した
    // 発言に限り、決定的パターンで link 意図へ倒す。リンク
    // 出力自体は従来どおりコード側の固定文で、LLMにURLを
    // 生成させない。否定・引用・過去・他者宛ては除外する。
    internal static class LinkIntentFallback {
        internal sealed record Result(string? Kind, string Reason);

        private static readonly Regex linkWord = new(
            @"リンク|\burl\b|\blink\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        // 文中のどこにあってもよいリンク要求。
        private static readonly Regex linkRequest = new(
            @"(リンク|url).{0,12}(出せる|出して|ちょうだい|ください|下さい|ほしい|欲しい|くれる|くれない|教えて|見せて|貼って|送って|ある|ありますか)"
            + @"|(さっき|その|この|話題)の(記事の)?リンク"
            + @"|記事のリンク"
            + @"|\b(link|url) please\b|\b(send|share|give)( me)? the (link|url)\b"
            + @"|\bcan you (send|share|give)( me)? the (link|url)\b"
            + @"|\blink to (that|the) (article|story|topic)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        // リンク語は無いが直近話題への言及らしい短い発言。
        // 直近話題がある場合だけ呼び出し側で link へ倒す。
        private static readonly Regex topicReference = new(
            @"^(内容知りたいな?|内容教えて|さっきの話題|その話題|その記事|さっきの記事|続き知りたいな?)[。．.!！?？\s]*$"
            + @"|^(tell me more|what was that (article|story|topic))[^a-z]*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex excluded = new(
            @"リンク(は|を)?(出さない|出さなく|いらない|不要|出すな)|出さなくていい"
            + @"|リンク(くれた|もらった|見た)"
            + @"|(さん|ちゃん|くん|君|彼|彼女|みんな|あなた|あんた)に(リンク|url)"
            + @"|「[^」]*(リンク|url)[^」]*」|『[^』]*(リンク|url)[^』]*』"
            + @"|\b(don't|do not|never) (send|share) (me )?(the )?(link|url)\b"
            + @"|\bno (link|url) (needed|thanks)\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        internal static Result Classify(string message, IReadOnlyList<string> botNames) {
            string text = BotAddressing.StripLeadingName(message, botNames);
            if (excluded.IsMatch(text)) {
                return new Result(null, linkWord.IsMatch(text) ? "excluded" : "none");
            }
            if (linkRequest.IsMatch(text)) return new Result("link", "link-request");
            if (text.Length <= 40 && topicReference.IsMatch(text)) {
                return new Result(null, "topic-reference");
            }
            return new Result(null, linkWord.IsMatch(text) ? "link-word-only" : "none");
        }
    }

    // 巡回停止/再開・既知場所テレポートのタグ漏れ受け皿。
    // 2026-12-28実地事例: IM「巡回を止めて」に返事だけして
    // タグが出ず、確認待ちが作られなかった。厳格パターンは
    // IntentL2Arguments (発言全体一致) を流用し、否定・引用・
    // 仮定・他者への依頼は一致しない。倒した先でも権限表・
    // 90秒確認・実行時再検証をすべて通る。既知場所かどうか
    // (Askableな場所への一致) は呼び出し側が候補照合で確かめ、
    // 一致しない「○○へ行って」は倒さない。
    internal static class PatrolTeleportIntentFallback {
        internal sealed record Result(string? Kind, string Reason, string Argument = "");

        private static readonly Regex patrolWord = new(
            @"巡回|\bpatrol\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex teleportWord = new(
            @"テレポート|\bteleport\b|へ行って|に行って|\bgo to\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        internal static Result Classify(string message, IReadOnlyList<string> botNames) {
            foreach (string kind in new[] { "patrolPauseCommand", "patrolResumeCommand" }) {
                if (IntentL2Arguments.Parse(kind, message, botNames) != null)
                    return new Result(kind, "strict-pattern");
            }
            var teleport = IntentL2Arguments.Parse("teleportCommand", message, botNames);
            if (teleport != null && teleport.Argument.Length > 0) {
                // 座標形式 (シム名/x/y/z) は既知場所名ではないので
                // ここでは倒さない (旧コマンドの逃げ道は従来どおり)。
                if (teleport.Argument.Contains('/'))
                    return new Result(null, "location-form", teleport.Argument);
                return new Result("teleportCommand", "strict-pattern", teleport.Argument);
            }
            string text = (message ?? "").Trim();
            if (patrolWord.IsMatch(text)) return new Result(null, "patrol-word-only");
            if (teleportWord.IsMatch(text)) return new Result(null, "teleport-word-only");
            return new Result(null, "none");
        }
    }
}
