using System.Net;
using System.Text;
using System.Text.Json;
using _2ndbot.Commands;

internal static class BackchannelTests {
    public static async Task RunAsync(byte[] wav) {
        await TestClassifiersAsync();

        string root = Path.Combine(Path.GetTempPath(), "2ndbot-backchannel-test-" + Guid.NewGuid().ToString("N"));
        string bot = Path.Combine(root, "bot");
        string defaults = Path.Combine(root, "defaults");
        string customVoice = Path.Combine(bot, "voice");
        string defaultVoice = Path.Combine(defaults, "voice");
        Directory.CreateDirectory(customVoice);
        Directory.CreateDirectory(defaultVoice);
        string customUn = Path.Combine(customVoice, "un.wav");
        string defaultUn = Path.Combine(defaultVoice, "un.wav");
        string defaultHee = Path.Combine(defaultVoice, "hee.wav");
        try {
            int calls = 0;
            string selection = "un";
            string? played = null;
            bool connected = true;
            var clock = new TestClock();
            var channel = new VoiceBackchannel(bot, defaults,
                (text, token) => { calls++; return Task.FromResult(selection); },
                () => connected,
                (name, path, started, token) => {
                    played = path;
                    started();
                    return Task.CompletedTask;
                }, clock);
            await channel.HandleAsync("hello", CancellationToken.None);
            if (calls != 0) throw new Exception("missing files called classifier");
            await File.WriteAllBytesAsync(defaultUn, wav);
            await File.WriteAllBytesAsync(defaultHee, wav);
            connected = false;
            await channel.HandleAsync("hello", CancellationToken.None);
            if (calls != 0) throw new Exception("disconnected voice called classifier");
            connected = true;
            await channel.HandleAsync("hello", CancellationToken.None);
            if (calls != 1 || played != defaultUn) throw new Exception("default WAV not selected");
            await File.WriteAllBytesAsync(customUn, wav);
            await channel.HandleAsync("hello", CancellationToken.None);
            if (calls != 1) throw new Exception("cooldown did not prevent classification");
            clock.Advance(TimeSpan.FromSeconds(10));
            played = null;
            await channel.HandleAsync("hello", CancellationToken.None);
            if (calls != 2 || played != null) throw new Exception("same backchannel repeated");
            selection = "hee";
            await channel.HandleAsync("hello", CancellationToken.None);
            if (played != defaultHee) throw new Exception("different backchannel not played");
            clock.Advance(TimeSpan.FromSeconds(10));
            selection = "un";
            await channel.HandleAsync("hello", CancellationToken.None);
            if (played != customUn) throw new Exception("custom WAV did not override default");
            clock.Advance(TimeSpan.FromSeconds(10));
            selection = "unun";
            played = null;
            await channel.HandleAsync("hello", CancellationToken.None);
            if (played != null) throw new Exception("missing selected WAV played");

            var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            int pendingCalls = 0;
            int stalePlayback = 0;
            channel = new VoiceBackchannel(bot, defaults,
                (text, token) => { pendingCalls++; return pending.Task; }, () => connected,
                (name, path, started, token) => { stalePlayback++; return Task.CompletedTask; });
            using var cancel = new CancellationTokenSource();
            var first = channel.HandleAsync("hello", cancel.Token);
            await channel.HandleAsync("hello", CancellationToken.None);
            if (pendingCalls != 1) throw new Exception("classifications ran concurrently");
            cancel.Cancel();
            pending.SetResult("un");
            await first;
            if (stalePlayback != 0) throw new Exception("cancelled classification played");

            pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            first = channel.HandleAsync("hello", CancellationToken.None);
            connected = false;
            pending.SetResult("un");
            await first;
            if (stalePlayback != 0) throw new Exception("disconnected classification played");
            connected = true;

            int startedCount = 0;
            int samples = 0;
            await VoiceBackchannel.PlayAsync(customUn, () => startedCount++, () => true,
                (pcm, token) => { samples += pcm.Length; return Task.CompletedTask; }, CancellationToken.None);
            if (startedCount != 1 || samples < 48000 || samples > 48000 * 3)
                throw new Exception("WAV decoding did not produce expected samples");
            var stereo = (byte[])wav.Clone();
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(stereo.AsSpan(22), 2);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(stereo.AsSpan(24), 24000);
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(stereo.AsSpan(32), 4);
            await File.WriteAllBytesAsync(customUn, stereo);
            samples = 0;
            await VoiceBackchannel.PlayAsync(customUn, () => { }, () => true,
                (pcm, token) => { samples += pcm.Length; return Task.CompletedTask; }, CancellationToken.None);
            if (samples < 48000 || samples > 48000 * 3)
                throw new Exception("stereo 24 kHz WAV was not resampled to mono 48 kHz");
            await File.WriteAllBytesAsync(customUn, new byte[] { 1, 2, 3 });
            try {
                await VoiceBackchannel.PlayAsync(customUn, () => throw new Exception("invalid WAV played"), () => true,
                    (pcm, token) => Task.CompletedTask, CancellationToken.None);
                throw new Exception("invalid WAV accepted");
            } catch (SoundFlow.Backends.MiniAudio.MiniaudioException) {
            }
        } finally {
            File.Delete(customUn);
            File.Delete(defaultUn);
            File.Delete(defaultHee);
            Directory.Delete(customVoice);
            Directory.Delete(defaultVoice);
            Directory.Delete(bot);
            Directory.Delete(defaults);
            Directory.Delete(root);
        }
    }

    private static async Task TestClassifiersAsync() {
        var handler = new ClassifierHandler();
        using var http = new HttpClient(handler);
        var gemini = new VoiceBackchannelClassifier("fake-key", null, "fake-key", null, http);
        if (await gemini.ClassifyAsync("hello", CancellationToken.None) != "un" || handler.Calls != 2)
            throw new Exception("Gemini classifier or fallback failed");
        handler.Calls = 0;
        handler.OpenAi = true;
        var openai = new VoiceBackchannelClassifier(null, null, "fake-key", "custom-model", http);
        if (await openai.ClassifyAsync("hello", CancellationToken.None) != "hee" || handler.Calls != 2)
            throw new Exception("OpenAI classifier or fallback failed");
        handler.Invalid = true;
        try {
            await openai.ClassifyAsync("hello", CancellationToken.None);
            throw new Exception("invalid classification accepted");
        } catch (FormatException) {
        }
    }

    private sealed class TestClock : TimeProvider {
        private long ticks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => ticks;
        public void Advance(TimeSpan amount) => ticks += amount.Ticks;
    }

    private sealed class ClassifierHandler : HttpMessageHandler {
        public int Calls;
        public bool OpenAi;
        public bool Invalid;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
            Calls++;
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            if (OpenAi) {
                if (request.RequestUri?.AbsolutePath != "/v1/chat/completions" ||
                    body.RootElement.GetProperty("messages")[1].GetProperty("content").GetString() != "hello")
                    throw new Exception("invalid OpenAI classifier request");
                if (Calls == 1) {
                    if (body.RootElement.GetProperty("model").GetString() != "custom-model")
                        throw new Exception("configured OpenAI model not tried first");
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }
                if (Calls == 2 && body.RootElement.GetProperty("model").GetString() != "gpt-4o-mini")
                    throw new Exception("OpenAI fallback order changed");
                return Json(Invalid ? "{\"choices\":[{\"message\":{\"content\":\"un and hee\"}}]}" :
                    "{\"choices\":[{\"message\":{\"content\":\"hee\"}}]}");
            }
            if (!request.RequestUri!.Host.Contains("googleapis.com") ||
                body.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString() != "hello")
                throw new Exception("invalid Gemini classifier request");
            if (Calls == 1) return new HttpResponseMessage(HttpStatusCode.NotFound);
            return Json("{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"un\"}]}}]}");
        }

        private static HttpResponseMessage Json(string content) => new HttpResponseMessage(HttpStatusCode.OK) {
            Content = new StringContent(content, Encoding.UTF8, "application/json")
        };
    }
}
