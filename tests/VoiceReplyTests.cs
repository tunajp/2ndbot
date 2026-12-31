using System.Net;
using System.Text;
using System.Text.Json;
using _2ndbot.Commands;
using SecondBot.Client;

internal static class VoiceReplyTests {
    public static async Task RunAsync() {
        TestJoinDecision();
        TestAddressing();
        await TestGateAsync();
        foreach (var api in new[] { ChatApi.gemini, ChatApi.chatgpt }) {
            await TestProviderAsync(api, maySkip: true);
            await TestProviderAsync(api, maySkip: false);
            await TestHistoryAsync(api);
        }
        await TestCancelledReplyAsync();
    }

    private static void TestJoinDecision() {
        var now = new DateTime(2026, 12, 21, 6, 30, 0);
        // ボイス不可の区画では参加しない
        if (VoiceProbe.ShouldAttemptJoin(false, false, DateTime.MinValue, now, true))
            throw new Exception("voice join attempted where voice is not allowed");
        // 移動してボイス可になったらすぐ参加する
        if (!VoiceProbe.ShouldAttemptJoin(true, false, now, now, true))
            throw new Exception("voice join not attempted after moving to a voice parcel");
        // 参加処理中は重ねない
        if (VoiceProbe.ShouldAttemptJoin(true, true, DateTime.MinValue, now, true))
            throw new Exception("voice join attempted while already joining");
        // 状態が変わらない失敗直後は再試行を急がない
        if (VoiceProbe.ShouldAttemptJoin(true, false, now.AddSeconds(-10), now, false))
            throw new Exception("voice join retried too soon");
        // 間隔が空けば再試行する
        if (!VoiceProbe.ShouldAttemptJoin(true, false, now.AddSeconds(-31), now, false))
            throw new Exception("voice join retry missing after interval");
    }

    private static void TestAddressing() {
        var tagger = NMeCab.Specialized.MeCabIpaDicTagger.Create();
        bool Match(string text, params string[] names) =>
            VoiceAddressing.IsAddressed(text, names, tagger, CancellationToken.None);
        foreach (string text in new[] { "立川君、こんにちは", "橘君、こんにちは", "立科、こんにちは" })
            if (!Match(text, "立川君")) throw new Exception("voice name recognition missed: " + text);
        foreach (string text in new[] { "田中君、こんにちは", "今日は楽しいね", "立方体がある" })
            if (Match(text, "立川君")) throw new Exception("unrelated voice matched a nickname: " + text);
        if (Match("橘君", "", "立") || Match("こんにちは"))
            throw new Exception("short or empty nickname matched");
    }

    private static async Task TestHistoryAsync(ChatApi initialApi) {
        string root = Path.Combine(Path.GetTempPath(), "2ndbot-voice-history-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string version = Path.Combine(root, "data-version.txt");
        await File.WriteAllTextAsync(version, "1");
        try {
            var bot = new BotData("test", "bot", root);
            var handler = new HistoryHandler();
            using var http = new TestHttpClients(handler);
            var output = new List<string>();
            var talk = new IdleTalkCommand(new MyClient(), bot, "BOT", "ボク", http.Create, output.Add, _ => { }) {
                RecentChatLines = new List<string> { "Sensitive Speaker: private context" }
            };
            void SetApi(ChatApi api) => talk.setKeys(api, "fake-key", "fake-key", null);
            async Task Turn(string text, string answer, bool maySkip = false) {
                handler.Answers.Enqueue(answer);
                await talk.ExecuteVoiceAsync(text, maySkip, CancellationToken.None);
            }
            SetApi(initialApi);
            await Turn("第一声", "返答1");
            await Turn("見送る", "[[skip]]", true);
            await Turn("エラー", "ERROR");
            await Turn("指名", "[[skip]]");
            if (output.Count != 3 || output[0] != "返答1" || output[2] != "うん！")
                throw new Exception("voice skip, error or addressed reply handling failed");

            SetApi(initialApi == ChatApi.gemini ? ChatApi.chatgpt : ChatApi.gemini);
            await Turn("続き", "返答2");
            var expected = new[] {
                ("user", "第一声"), ("assistant", "返答1"),
                ("user", "指名"), ("assistant", "うん！"), ("user", "続き")
            };
            if (!handler.Requests[^1].SequenceEqual(expected))
                throw new Exception("voice history included skipped/failed turns or had incorrect order");

            for (int i = 0; i < 10; i++) await Turn("発言" + i, "返答" + i);
            await Turn("検証", "了解");
            var latest = handler.Requests[^1];
            if (latest.Count != 21 || latest[^1] != ("user", "検証") ||
                latest.Take(20).Where((entry, index) =>
                    entry != (index % 2 == 0 ? "user" : "assistant",
                        (index % 2 == 0 ? "発言" : "返答") + (index / 2))).Any())
                throw new Exception("voice history did not retain the last ten complete turns");
            if (Directory.GetFiles(Path.Combine(root, "memory"))
                    .Count(f => Path.GetFileName(f) != "api-usage.json"
                        && Path.GetFileName(f) != "runtime-state.json"
                        && Path.GetFileName(f) != "runtime-state.salt") != 0)
                throw new Exception("voice history was persisted as speaker memory");
        } finally {
            File.Delete(version);
            Directory.Delete(Path.Combine(root, "log"));
            Directory.Delete(Path.Combine(root, "memory"), true);
            Directory.Delete(root);
        }
    }

    private static async Task TestCancelledReplyAsync() {
        string root = Path.Combine(Path.GetTempPath(), "2ndbot-voice-cancel-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string version = Path.Combine(root, "data-version.txt");
        await File.WriteAllTextAsync(version, "1");
        try {
            var bot = new BotData("test", "bot", root);
            var handler = new ReplyHandler(ChatApi.gemini, true) { Delay = true };
            using var http = new TestHttpClients(handler);
            var output = new List<string>();
            var talk = new IdleTalkCommand(new MyClient(), bot, "BOT", "ボク", http.Create, output.Add, _ => { });
            talk.setKeys(ChatApi.gemini, null, "fake-key", null);
            using var cancel = new CancellationTokenSource();
            Task reply = talk.ExecuteVoiceAsync("こんにちは", true, cancel.Token);
            await handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancel.Cancel();
            handler.Release.SetResult();
            await reply;
            if (output.Count != 0) throw new Exception("cancelled voice request sent a reply");
            handler.Delay = false;
            await talk.ExecuteVoiceAsync("こんにちは", true, CancellationToken.None);
            if (handler.InputOccurrences.Count != 2 || handler.InputOccurrences[1] != 1)
                throw new Exception("cancelled voice request was added to history");
        } finally {
            File.Delete(version);
            Directory.Delete(Path.Combine(root, "log"));
            Directory.Delete(Path.Combine(root, "memory"), true);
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
        await gate.HandleAsync("hello", true, true, true, Reply, CancellationToken.None, false);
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
            using var http = new TestHttpClients(handler);
            var output = new List<string>();
            var typing = new List<bool>();
            var talk = new IdleTalkCommand(new MyClient(), bot, "BOT", "ボク", http.Create, output.Add, typing.Add) {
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
            var memoryFiles = Directory.GetFiles(Path.Combine(root, "memory"))
                    .Select(Path.GetFileName)
                    .Where(f => f != "api-usage.json"
                        && f != "runtime-state.json"
                        && f != "runtime-state.salt")
                    .ToList();
            if (memoryFiles.Count != 0)
                throw new Exception("anonymous voice created speaker memory: "
                    + string.Join(",", memoryFiles));
        } finally {
            File.Delete(version);
            Directory.Delete(Path.Combine(root, "log"));
            Directory.Delete(Path.Combine(root, "memory"), true);
            Directory.Delete(root);
        }
    }

    private sealed class TestClock : TimeProvider {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => ticks;
        public void Advance(TimeSpan amount) => ticks += amount.Ticks;
    }

    private sealed class TestHttpClients(HttpMessageHandler handler) : IDisposable {
        private readonly List<HttpClient> clients = new();
        public HttpClient Create() {
            var client = new HttpClient(handler, disposeHandler: false);
            clients.Add(client);
            return client;
        }
        public void Dispose() {
            foreach (var client in clients) client.Dispose();
            handler.Dispose();
        }
    }

    private sealed class HistoryHandler : HttpMessageHandler {
        public readonly Queue<string> Answers = new();
        public readonly List<List<(string Role, string Text)>> Requests = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
            string payload = await request.Content!.ReadAsStringAsync(token);
            using var json = JsonDocument.Parse(payload);
            if (payload.Contains("Sensitive Speaker") || payload.Contains("00000000-0000-0000-0000-000000000000"))
                throw new Exception("private context leaked into voice history");
            bool gemini = request.RequestUri!.Host.Contains("googleapis.com");
            var turns = new List<(string, string)>();
            foreach (var item in json.RootElement.GetProperty(gemini ? "contents" : "messages").EnumerateArray()) {
                string role = item.GetProperty("role").GetString()!;
                if (role == "system") continue;
                string text = gemini
                    ? item.GetProperty("parts")[0].GetProperty("text").GetString()!
                    : item.GetProperty("content").GetString()!;
                turns.Add((role == "model" ? "assistant" : role, text));
            }
            Requests.Add(turns);
            string answer = Answers.Dequeue();
            if (answer == "ERROR") return new HttpResponseMessage(HttpStatusCode.BadRequest) {
                Content = new StringContent("{\"error\":{\"code\":\"invalid_request\",\"message\":\"error\"}}")
            };
            string content = gemini
                ? JsonSerializer.Serialize(new { candidates = new[] { new { content = new { parts = new[] { new { text = answer } } } } } })
                : JsonSerializer.Serialize(new {
                    id = "test", @object = "chat.completion", created = 1, model = "test",
                    choices = new[] { new { index = 0, message = new { role = "assistant", content = answer }, finish_reason = "stop" } }
                });
            return new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent(content, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class ReplyHandler(ChatApi api, bool maySkip) : HttpMessageHandler {
        public int Calls;
        public bool Delay;
        public readonly List<int> InputOccurrences = new();
        public TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
            Calls++;
            string payload = await request.Content!.ReadAsStringAsync(token);
            using var json = JsonDocument.Parse(payload);
            InputOccurrences.Add(Strings(json.RootElement).Count(value => value == "こんにちは"));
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
