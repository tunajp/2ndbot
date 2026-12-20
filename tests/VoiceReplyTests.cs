using System.Net;
using System.Text;
using System.Text.Json;
using _2ndbot.Commands;
using SecondBot.Client;

internal static class VoiceReplyTests {
    public static async Task RunAsync() {
        await TestGateAsync();
        foreach (var api in new[] { ChatApi.gemini, ChatApi.chatgpt }) {
            await TestProviderAsync(api, maySkip: true);
            await TestProviderAsync(api, maySkip: false);
        }
        await TestCancelledReplyAsync();
    }

    private static async Task TestCancelledReplyAsync() {
        string root = Path.Combine(Path.GetTempPath(), "2ndbot-voice-cancel-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string version = Path.Combine(root, "data-version.txt");
        await File.WriteAllTextAsync(version, "1");
        try {
            var bot = new BotData("test", "bot", root);
            var handler = new ReplyHandler(ChatApi.gemini, true) { Delay = true };
            using var http = new HttpClient(handler);
            var output = new List<string>();
            var talk = new IdleTalkCommand(new MyClient(), bot, "BOT", "ボク", http, output.Add, _ => { });
            talk.setKeys(ChatApi.gemini, null, "fake-key", null);
            using var cancel = new CancellationTokenSource();
            Task reply = talk.ExecuteVoiceAsync("こんにちは", true, cancel.Token);
            await handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancel.Cancel();
            handler.Release.SetResult();
            await reply;
            if (output.Count != 0) throw new Exception("cancelled voice request sent a reply");
        } finally {
            File.Delete(version);
            Directory.Delete(Path.Combine(root, "log"));
            Directory.Delete(Path.Combine(root, "memory"));
            Directory.Delete(root);
        }
    }

    private static async Task TestGateAsync() {
        var clock = new TestClock();
        var gate = new VoiceReply(clock);
        int calls = 0;
        bool skipped = false;
        Task Reply(string text, bool maySkip, CancellationToken token) {
            calls++;
            skipped = maySkip;
            return Task.CompletedTask;
        }
        await gate.HandleAsync("hello", false, false, true, Reply, CancellationToken.None);
        await gate.HandleAsync("hello", true, true, false, Reply, CancellationToken.None);
        await gate.HandleAsync(" ", true, true, true, Reply, CancellationToken.None);
        if (calls != 0) throw new Exception("ineligible voice reached conversation");
        await gate.HandleAsync("hello", true, false, true, Reply, CancellationToken.None);
        if (calls != 1 || skipped) throw new Exception("addressed voice not accepted in nominate mode");
        clock.Advance(TimeSpan.FromSeconds(19));
        await gate.HandleAsync("hello", false, true, true, Reply, CancellationToken.None);
        if (calls != 1) throw new Exception("voice reply cooldown not enforced");
        clock.Advance(TimeSpan.FromSeconds(1));
        await gate.HandleAsync("hello", false, true, true, Reply, CancellationToken.None);
        if (calls != 2 || !skipped) throw new Exception("unaddressed all-mode voice did not enable skip");

        clock.Advance(TimeSpan.FromSeconds(20));
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Delayed(string text, bool maySkip, CancellationToken token) {
            calls++;
            return pending.Task;
        }
        Task first = gate.HandleAsync("hello", true, true, true, Delayed, CancellationToken.None);
        await gate.HandleAsync("hello", true, true, true, Reply, CancellationToken.None);
        if (calls != 3) throw new Exception("concurrent voice replies accepted");
        clock.Advance(TimeSpan.FromSeconds(30));
        pending.SetResult();
        await first;
        await gate.HandleAsync("hello", true, true, true, Reply, CancellationToken.None);
        if (calls != 3) throw new Exception("cooldown did not start at completion");
        clock.Advance(TimeSpan.FromSeconds(20));
        await gate.HandleAsync("hello", true, true, true, Reply, CancellationToken.None);
        if (calls != 4) throw new Exception("cooldown was extended by a skipped attempt");
    }

    private static async Task TestProviderAsync(ChatApi api, bool maySkip) {
        string root = Path.Combine(Path.GetTempPath(), "2ndbot-voice-reply-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string version = Path.Combine(root, "data-version.txt");
        await File.WriteAllTextAsync(version, "1");
        try {
            var bot = new BotData("test", "bot", root);
            var handler = new ReplyHandler(api, maySkip);
            using var http = new HttpClient(handler);
            var output = new List<string>();
            var typing = new List<bool>();
            var talk = new IdleTalkCommand(new MyClient(), bot, "BOT", "ボク", http, output.Add, typing.Add) {
                RecentChatLines = new List<string> { "Sensitive Speaker: private context 12345678-1234-1234-1234-123456789abc" }
            };
            talk.setKeys(api, "fake-key", "fake-key", null);
            await talk.ExecuteVoiceAsync("こんにちは", maySkip, CancellationToken.None);
            if (handler.Calls != 1 || typing.Count != 2 || !typing[0] || typing[1])
                throw new Exception("voice conversation did not use configured provider");
            if (maySkip && output.Count != 0)
                throw new Exception("skip was sent to chat");
            if (!maySkip && (output.Count != 1 || output[0] != "こんにちは！"))
                throw new Exception("voice reply did not reach public chat");
            if (Directory.GetFiles(Path.Combine(root, "memory")).Length != 0)
                throw new Exception("anonymous voice created speaker memory");
        } finally {
            File.Delete(version);
            Directory.Delete(Path.Combine(root, "log"));
            Directory.Delete(Path.Combine(root, "memory"));
            Directory.Delete(root);
        }
    }

    private sealed class TestClock : TimeProvider {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => ticks;
        public void Advance(TimeSpan amount) => ticks += amount.Ticks;
    }

    private sealed class ReplyHandler(ChatApi api, bool maySkip) : HttpMessageHandler {
        public int Calls;
        public bool Delay;
        public TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
            Calls++;
            string payload = await request.Content!.ReadAsStringAsync(token);
            using var json = JsonDocument.Parse(payload);
            string normalized = string.Join("\n", Strings(json.RootElement));
            if (normalized.Contains("Sensitive Speaker") || normalized.Contains("12345678-1234-1234-1234-123456789abc") ||
                normalized.Contains("00000000-0000-0000-0000-000000000000"))
                throw new Exception("speaker identity leaked into voice prompt");
            if (api == ChatApi.gemini) {
                if (!request.RequestUri!.Host.Contains("googleapis.com") ||
                    !normalized.Contains("近くの声") || normalized.Contains("[[skip]]") != maySkip ||
                    !normalized.Contains("こんにちは"))
                    throw new Exception("invalid Gemini voice request");
                if (Delay) {
                    Entered.SetResult();
                    await Release.Task;
                    return Json("{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"こんにちは！\"}]}}]}");
                }
                return Json("{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"" +
                    (maySkip ? "[[skip]]" : "こんにちは！") + "\"}]}}]}");
            }
            if (request.RequestUri!.AbsolutePath != "/v1/chat/completions" ||
                !normalized.Contains("近くの声") || normalized.Contains("[[skip]]") != maySkip || !normalized.Contains("こんにちは"))
                throw new Exception("invalid ChatGPT voice request");
            return Json("{\"id\":\"test\",\"object\":\"chat.completion\",\"created\":1,\"model\":\"test\"," +
                "\"choices\":[{\"index\":0,\"message\":{\"role\":\"assistant\",\"content\":\"" +
                (maySkip ? "[[skip]]" : "こんにちは！") + "\"},\"finish_reason\":\"stop\"}]}");
        }

        private static HttpResponseMessage Json(string content) => new HttpResponseMessage(HttpStatusCode.OK) {
            Content = new StringContent(content, Encoding.UTF8, "application/json")
        };

        private static IEnumerable<string> Strings(JsonElement element) {
            if (element.ValueKind == JsonValueKind.String) yield return element.GetString() ?? "";
            else if (element.ValueKind == JsonValueKind.Array) {
                foreach (var child in element.EnumerateArray())
                    foreach (string value in Strings(child)) yield return value;
            } else if (element.ValueKind == JsonValueKind.Object) {
                foreach (var property in element.EnumerateObject())
                    foreach (string value in Strings(property.Value)) yield return value;
            }
        }
    }
}
