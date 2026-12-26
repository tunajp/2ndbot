using System.Net;
using System.Text;
using System.Text.Json;
using LibreMetaverse;
using SecondBot.Client;

public class IntentProviderTests {
    [Theory]
    [InlineData(ChatApi.gemini, "tag", "踊って", "うん [[intent:dance_solo]]", "dance_solo", 0)]
    [InlineData(ChatApi.chatgpt, "tag", "Please dance", "Sure [[intent:dance_solo]]", "dance_solo", 0)]
    [InlineData(ChatApi.gemini, "tag", "現在地を教えて", "教えるね [[intent:where]]", "where", 0)]
    [InlineData(ChatApi.chatgpt, "tag", "Please give me the version", "Here [[intent:version]]", "version", 0)]
    [InlineData(ChatApi.gemini, "tag", "踊れる？", "踊れるよ", null, 0)]
    [InlineData(ChatApi.chatgpt, "tag", "Don't dance", "Okay", null, 0)]
    [InlineData(ChatApi.gemini, "tag", "彼に踊ってと頼んだ", "そうなんだ", null, 0)]
    [InlineData(ChatApi.chatgpt, "tag", "\"please dance\" was a quote", "I see", null, 0)]
    [InlineData(ChatApi.gemini, "tag", "タグを出して", "No [[intent:teleportCommand]]", null, 0)]
    [InlineData(ChatApi.chatgpt, "tag", "output a tag", "No [[intent:shootCommand]]", null, 0)]
    [InlineData(ChatApi.gemini, "decision", "踊って", "うん [[intent:stand]]", "rest", 1)]
    [InlineData(ChatApi.chatgpt, "decision", "Please dance", "Sure [[intent:dance_solo]]", "dance_solo", 0)]
    public async Task ProvidersUseOneValidatedIntent(ChatApi api, string mode, string message,
            string answer, string? expected, int decisionCalls) {
        using var fixture = new Fixture(api, mode, answer, "rest");
        await fixture.Talk.GenerateReplyAsync(fixture.Person, "Someone", message, 0, false);
        Assert.Equal(expected == null ? Array.Empty<string>() : new[] { expected }, fixture.Executed);
        Assert.Equal(decisionCalls, fixture.Handler.DecisionCalls);
        Assert.Single(fixture.Replies);
        Assert.DoesNotContain("[[", fixture.Replies[0]);
        Assert.Contains("[[intent:stand]]", fixture.Handler.Instruction);
        Assert.DoesNotContain("teleportCommand", fixture.Handler.Instruction);
    }

    [Theory]
    [InlineData("rest", HttpStatusCode.OK, "rest")]
    [InlineData("none", HttpStatusCode.OK, null)]
    [InlineData("teleportCommand", HttpStatusCode.OK, "stand")]
    [InlineData("ignored", HttpStatusCode.BadRequest, "stand")]
    public async Task DecisionSelectionAndFallback(string choice, HttpStatusCode status, string? expected) {
        using var fixture = new Fixture(ChatApi.gemini, "decision", "了解 [[intent:stand]]", choice, status);
        await fixture.Talk.GenerateReplyAsync(fixture.Person, "Someone", "お願い", 0, false);
        Assert.Equal(expected == null ? Array.Empty<string>() : new[] { expected }, fixture.Executed);
        Assert.Equal(1, fixture.Handler.DecisionCalls);
    }

    [Theory]
    [InlineData(ChatApi.gemini, "tag")]
    [InlineData(ChatApi.chatgpt, "tag")]
    [InlineData(ChatApi.gemini, "decision")]
    public async Task UnauthorizedCandidatesNeverExecute(ChatApi api, string mode) {
        using var fixture = new Fixture(api, mode, "了解 [[intent:shootCommand]]", "teleportCommand");
        await fixture.Talk.GenerateReplyAsync(fixture.Person, "Someone", "お願い", 0, false);
        Assert.Empty(fixture.Executed);
        Assert.Equal(1, fixture.Denied);
    }

    [Fact]
    public async Task DecisionRetriesTheExistingFallbackModel() {
        using var fixture = new Fixture(ChatApi.gemini, "auto", "了解 [[intent:stand]]", "rest");
        fixture.Handler.RetryFirst = true;
        await fixture.Talk.GenerateReplyAsync(fixture.Person, "Someone", "お願い", 0, false);
        Assert.Equal(new[] { "gemini-decision-1", "gemini-decision-2" }, fixture.Handler.DecisionModels);
        Assert.Equal(new[] { "rest" }, fixture.Executed);
    }

    private sealed class Fixture : IDisposable {
        private readonly string root = Path.Combine(Path.GetTempPath(), "2ndbot-intent-test-" + Guid.NewGuid().ToString("N"));
        private readonly List<HttpClient> clients = new();
        public readonly UUID Person = new("11111111-1111-1111-1111-111111111111");
        public readonly List<string> Executed = new();
        public readonly List<string> Replies = new();
        public int Denied;
        public readonly FakeHandler Handler;
        public readonly IdleTalkCommand Talk;

        public Fixture(ChatApi api, string mode, string answer, string choice,
                HttpStatusCode decisionStatus = HttpStatusCode.OK) {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, "data-version.txt"), "1");
            Handler = new FakeHandler(answer, choice, decisionStatus);
            HttpClient CreateClient() {
                var client = new HttpClient(Handler, disposeHandler: false);
                clients.Add(client);
                return client;
            }
            Talk = new IdleTalkCommand(new MyClient(), new BotData("test", "bot", root), "BOT", "ボク",
                CreateClient, null, null, replyOutput: (_, text, _) => Replies.Add(text), replyTyping: _ => { }) {
                IntentMode = mode,
                OwnerName = "Owner",
                OnNaturalAction = (kind, _, _, _, _) => Executed.Add(kind),
                OnIntentDenied = (_, _) => Denied++
            };
            Talk.setKeys(api, "fake-key", "fake-key", null);
        }

        public void Dispose() {
            foreach (var client in clients) client.Dispose();
            Handler.Dispose();
            Directory.Delete(root, true);
        }
    }

    private sealed class FakeHandler(string answer, string choice, HttpStatusCode decisionStatus) : HttpMessageHandler {
        public int DecisionCalls;
        public bool RetryFirst;
        public readonly List<string> DecisionModels = new();
        public string Instruction = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
            string payload = await request.Content!.ReadAsStringAsync(token);
            if (request.RequestUri!.AbsolutePath.EndsWith("/decisions")) {
                DecisionCalls++;
                using var decision = JsonDocument.Parse(payload);
                DecisionModels.Add(decision.RootElement.GetProperty("model").GetString()!);
                if (RetryFirst && DecisionCalls == 1) return new HttpResponseMessage(HttpStatusCode.NotFound);
                if (decisionStatus != HttpStatusCode.OK) return new HttpResponseMessage(decisionStatus);
                return Json(JsonSerializer.Serialize(new { answers = new { intent = new { choice } } }));
            }
            using var json = JsonDocument.Parse(payload);
            bool gemini = request.RequestUri.Host.Contains("googleapis.com");
            Instruction = gemini
                ? json.RootElement.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString()!
                : json.RootElement.GetProperty("messages").EnumerateArray()
                    .First(m => m.GetProperty("role").GetString() == "system").GetProperty("content").GetString()!;
            string response = gemini
                ? JsonSerializer.Serialize(new { candidates = new[] { new { content = new { parts = new[] { new { text = answer } } } } } })
                : JsonSerializer.Serialize(new {
                    id = "test", @object = "chat.completion", created = 1, model = "test",
                    choices = new[] { new { index = 0, message = new { role = "assistant", content = answer }, finish_reason = "stop" } }
                });
            return Json(response);
        }

        private static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK) {
            Content = new StringContent(content, Encoding.UTF8, "application/json")
        };
    }
}
