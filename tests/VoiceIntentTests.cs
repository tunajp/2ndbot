using System.Net;
using System.Text;
using System.Text.Json;
using SecondBot.Client;

internal static class VoiceIntentTests {
    public static async Task RunAsync() {
        TestAllowedKinds();
        TestConfirmationPhrases();
        foreach (var api in new[] { ChatApi.gemini, ChatApi.chatgpt }) {
            await TestL1ConfirmationAsync(api);
            await TestDeniedAndUnaddressedAsync(api);
        }
        await TestNegativeAndExpiryAsync();
        await TestL0Async();
    }

    private static void TestAllowedKinds() {
        foreach (string kind in new[] {
                "version", "link", "where", "dance_solo", "sit_pad",
                "sit_chair", "stand", "loiter", "stop", "rest" }) {
            if (!VoiceIntent.Allowed(IntentCatalog.Find(kind)))
                throw new Exception("voice intent should be allowed: " + kind);
        }
        foreach (string kind in new[] {
                "help", "manual", "gal_on", "gal_off", "sitCommand",
                "followCommand", "teleportCommand", "groupCommand",
                "attachCommand", "exitCommand", "patrolPauseCommand",
                "shootCommand" }) {
            if (VoiceIntent.Allowed(IntentCatalog.Find(kind)))
                throw new Exception("voice intent should be denied: " + kind);
        }
        var raised = SecuritySettings.FromJson(
            "{\"intents\":{\"dance_solo\":\"friend\"}}");
        if (VoiceIntent.Allowed(IntentCatalog.Find("dance_solo"), raised))
            throw new Exception("raised minimum must disable voice intent");
        string instruction = VoiceIntent.Instruction();
        if (!instruction.Contains("[[intent:dance_solo]]")
                || instruction.Contains("teleportCommand")
                || instruction.Contains("sitCommand")
                || instruction.Contains("gal_on"))
            throw new Exception("voice instruction leaked a denied intent");
    }

    private static void TestConfirmationPhrases() {
        foreach (string text in new[] {
                "BOT、いいよ、やって", "いいよやって", "うん、やってください",
                "BOT, yes, do it", "go ahead, do it" }) {
            if (VoiceIntent.ClassifyConfirmation(text)
                    != VoiceConfirmation.Affirmative)
                throw new Exception("affirmative phrase missed: " + text);
        }
        foreach (string text in new[] {
                "はい", "yes", "やって", "今日はいい天気だね" }) {
            if (VoiceIntent.ClassifyConfirmation(text)
                    != VoiceConfirmation.None)
                throw new Exception("ordinary speech treated as confirmation: " + text);
        }
        foreach (string text in new[] {
                "やめて", "いいよ、やって。でもやめて", "never mind" }) {
            if (VoiceIntent.ClassifyConfirmation(text)
                    != VoiceConfirmation.Negative)
                throw new Exception("negative phrase missed: " + text);
        }
    }

    private static async Task TestL1ConfirmationAsync(ChatApi api) {
        using var fixture = new Fixture(api);
        fixture.Handler.Answers.Enqueue("いいよ [[intent:dance_solo]]");
        await fixture.Talk.ExecuteVoiceAsync(
            "BOT、踊って", false, CancellationToken.None);
        if (fixture.Executed.Count != 0)
            throw new Exception("voice L1 executed without confirmation");
        if (!fixture.Output[^1].Contains("BOT、いいよ、やって"))
            throw new Exception("voice confirmation prompt missing: "
                + fixture.Output[^1]);
        if (!fixture.Handler.Payloads[^1].Contains("[[intent:dance_solo]]")
                || fixture.Handler.Payloads[^1].Contains("teleportCommand"))
            throw new Exception("voice instruction was not limited to L1");
        int calls = fixture.Handler.Calls;
        await fixture.Talk.ExecuteVoiceAsync(
            "BOT、いいよ、やって", false, CancellationToken.None);
        if (!fixture.Executed.SequenceEqual(new[] { "dance_solo" }))
            throw new Exception("confirmed voice L1 did not execute");
        if (fixture.Handler.Calls != calls)
            throw new Exception("voice confirmation called the reply API");
        await fixture.Talk.ExecuteVoiceAsync(
            "BOT、いいよ、やって", false, CancellationToken.None);
        if (fixture.Executed.Count != 1)
            throw new Exception("voice confirmation executed twice");
    }

    private static async Task TestDeniedAndUnaddressedAsync(ChatApi api) {
        using var fixture = new Fixture(api);
        fixture.Handler.Answers.Enqueue("行くね [[intent:teleportCommand]]");
        await fixture.Talk.ExecuteVoiceAsync(
            "BOT、いつもの場所へ行って", false, CancellationToken.None);
        if (fixture.Executed.Count != 0
                || !fixture.Output[^1].Contains("声だけだと受けられない"))
            throw new Exception("voice L2 was not denied with a correction");
        fixture.Handler.Answers.Enqueue("踊るね [[intent:dance_solo]]");
        await fixture.Talk.ExecuteVoiceAsync(
            "誰か踊って", true, CancellationToken.None);
        if (fixture.Executed.Count != 0
                || fixture.Output[^1].Contains("いいよ、やって"))
            throw new Exception("unaddressed voice created a confirmation");
        if (fixture.Handler.Payloads[^1].Contains("[[intent:dance_solo]]"))
            throw new Exception("unaddressed voice received intent instruction");
    }

    private static async Task TestNegativeAndExpiryAsync() {
        using var fixture = new Fixture(ChatApi.gemini);
        fixture.Handler.Answers.Enqueue("いいよ [[intent:stand]]");
        await fixture.Talk.ExecuteVoiceAsync(
            "BOT、立って", false, CancellationToken.None);
        await fixture.Talk.ExecuteVoiceAsync(
            "やめて", false, CancellationToken.None);
        if (fixture.Executed.Count != 0)
            throw new Exception("negative voice confirmation executed");

        using var expiry = new Fixture(ChatApi.gemini);
        expiry.Handler.Answers.Enqueue("いいよ [[intent:loiter]]");
        await expiry.Talk.ExecuteVoiceAsync(
            "BOT、うろうろして", false, CancellationToken.None);
        expiry.Now = expiry.Now.AddSeconds(46);
        await expiry.Talk.ExecuteVoiceAsync(
            "BOT、いいよ、やって", false, CancellationToken.None);
        if (expiry.Executed.Count != 0
                || !expiry.Output[^1].Contains("時間が過ぎちゃった"))
            throw new Exception("expired voice confirmation executed");
    }

    private static async Task TestL0Async() {
        using var fixture = new Fixture(ChatApi.chatgpt);
        fixture.Handler.Answers.Enqueue("教えるね [[intent:where]]");
        await fixture.Talk.ExecuteVoiceAsync(
            "BOT、今どこ？", false, CancellationToken.None);
        if (!fixture.Executed.SequenceEqual(new[] { "where" }))
            throw new Exception("voice L0 did not execute");
        fixture.Handler.Answers.Enqueue("教えるね [[intent:where]]");
        await fixture.Talk.ExecuteVoiceAsync(
            "BOT、今どこ？", false, CancellationToken.None);
        if (fixture.Executed.Count != 1)
            throw new Exception("voice L0 cooldown was not enforced");
    }

    private sealed class Fixture : IDisposable {
        private readonly string root;
        private readonly TestHttpClients http;
        public readonly Handler Handler = new();
        public readonly IdleTalkCommand Talk;
        public readonly List<string> Output = new();
        public readonly List<string> Executed = new();
        public DateTimeOffset Now = DateTimeOffset.UtcNow;

        public Fixture(ChatApi api) {
            this.root = Path.Combine(Path.GetTempPath(),
                "2ndbot-voice-intent-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(this.root);
            File.WriteAllText(Path.Combine(this.root, "data-version.txt"), "1");
            var bot = new BotData("test", "bot", this.root);
            this.http = new TestHttpClients(this.Handler);
            this.Talk = new IdleTalkCommand(new MyClient(), bot, "BOT", "ボク",
                this.http.Create, this.Output.Add, _ => { }) {
                IntentBotNames = new[] { "BOT" },
                IntentNow = () => this.Now,
                OnNaturalAction = (kind, _, _, _, _) => this.Executed.Add(kind),
            };
            this.Talk.setKeys(api, "fake-key", "fake-key", null);
        }

        public void Dispose() {
            this.http.Dispose();
            Directory.Delete(this.root, true);
        }
    }

    private sealed class TestHttpClients(HttpMessageHandler handler) : IDisposable {
        private readonly List<HttpClient> clients = new();
        public HttpClient Create() {
            var client = new HttpClient(handler, disposeHandler: false);
            this.clients.Add(client);
            return client;
        }
        public void Dispose() {
            foreach (var client in this.clients) client.Dispose();
            handler.Dispose();
        }
    }

    private sealed class Handler : HttpMessageHandler {
        public readonly Queue<string> Answers = new();
        public readonly List<string> Payloads = new();
        public int Calls;

        protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken token) {
            this.Calls++;
            string payload = await request.Content!.ReadAsStringAsync(token);
            this.Payloads.Add(payload);
            string answer = this.Answers.Dequeue();
            bool gemini = request.RequestUri!.Host.Contains("googleapis.com");
            string content = gemini
                ? JsonSerializer.Serialize(new {
                    candidates = new[] {
                        new { content = new {
                            parts = new[] { new { text = answer } } } } } })
                : JsonSerializer.Serialize(new {
                    id = "test", @object = "chat.completion", created = 1,
                    model = "test",
                    choices = new[] { new {
                        index = 0,
                        message = new { role = "assistant", content = answer },
                        finish_reason = "stop" } } });
            return new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(content, Encoding.UTF8,
                    "application/json") };
        }
    }
}
