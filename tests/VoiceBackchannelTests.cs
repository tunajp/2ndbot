using System.Net;
using System.Text;
using System.Text.Json;
using System.Buffers.Binary;
using Concentus;
using Concentus.Structs;
using SoundFlow.Backends.MiniAudio;
using SoundFlow.Enums;
using SoundFlow.Structs;
using _2ndbot.Commands;

internal static class BackchannelTests {
    public static async Task RunAsync(byte[] wav) {
        await TestClassifiersAsync();
        await TestBundledUunAsync();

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

            var tone = (byte[])wav.Clone();
            int inputSamples = (tone.Length - 44) / 2;
            for (int i = 0; i < inputSamples; i++)
                BinaryPrimitives.WriteInt16LittleEndian(tone.AsSpan(44 + i * 2),
                    (short)(8000 * Math.Sin(2 * Math.PI * 500 * i / 48000)));
            await File.WriteAllBytesAsync(customUn, tone);
            int startedCount = 0, packets = 0, crossings = 0;
            var encodedPackets = new List<(uint Duration, byte[] Packet)>();
            var device = VoiceTransportTests.CreateAudioDevice();
            device.OnAudioSourceEncodedSample += (duration, packet) => encodedPackets.Add((duration, packet));
            short previous = 0;
            using var opus = OpusCodecFactory.CreateDecoder(48000, 2);
            var decoded = new short[1920];
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            await VoiceBackchannel.PlayAsync(device, customUn, () => startedCount++, () => true, CancellationToken.None);
            double elapsed = stopwatch.Elapsed.TotalSeconds;
            foreach (var (duration, packet) in encodedPackets) {
                if (duration != 960 || OpusPacketInfo.GetNumSamples(packet, 48000) != 960 ||
                    OpusPacketInfo.GetNumEncodedChannels(packet) != 1)
                    throw new Exception("incorrect Opus channel count or duration");
                if (opus.Decode(packet, decoded, 960) != 960) throw new Exception("incorrect decoded length");
                for (int i = 0; i < decoded.Length; i += 2) {
                    if (Math.Abs(decoded[i] - decoded[i + 1]) > 50) throw new Exception("stereo channels differ");
                    if (previous <= 0 && decoded[i] > 0) crossings++;
                    previous = decoded[i];
                }
                packets++;
            }
            int expectedPackets = (inputSamples + 959) / 960;
            double expectedSeconds = expectedPackets * 0.02;
            if (startedCount != 1 || packets != expectedPackets ||
                Math.Abs(elapsed - expectedSeconds) > 0.35 ||
                Math.Abs(crossings / expectedSeconds - 500) > 20)
                throw new Exception("WAV playback duration or pitch changed");
            var brokenDevice = VoiceTransportTests.CreateAudioDevice();
            brokenDevice.OnAudioSourceEncodedSample += (_, _) => throw new InvalidOperationException("test failure");
            bool failed = false;
            startedCount = 0;
            try {
                await VoiceBackchannel.PlayAsync(brokenDevice, customUn, () => startedCount++, () => true,
                    CancellationToken.None);
            } catch (InvalidOperationException) {
                failed = true;
            }
            if (!failed || startedCount != 0) throw new Exception("failed audio feed reported playback started");
            packets = 0;
            await VoiceBackchannel.PlayAsync(customUn, () => startedCount++, () => false,
                pcm => packets++, CancellationToken.None);
            if (packets != 0 || startedCount != 0) throw new Exception("disconnected playback sent audio");
            using (var playbackCancel = new CancellationTokenSource()) {
                packets = 0;
                try {
                    await VoiceBackchannel.PlayAsync(customUn, () => { }, () => true, pcm => {
                        packets++;
                        playbackCancel.Cancel();
                    }, playbackCancel.Token);
                    throw new Exception("cancelled playback continued");
                } catch (OperationCanceledException) when (playbackCancel.IsCancellationRequested) {
                }
                if (packets != 1) throw new Exception("cancelled playback sent extra packets");
            }
            var stereo = (byte[])wav.Clone();
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(stereo.AsSpan(22), 2);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(stereo.AsSpan(24), 24000);
            System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(stereo.AsSpan(32), 4);
            await File.WriteAllBytesAsync(customUn, stereo);
            packets = 0;
            await VoiceBackchannel.PlayAsync(customUn, () => { }, () => true,
                pcm => packets++, CancellationToken.None);
            if (packets != expectedPackets)
                throw new Exception("stereo 24 kHz WAV was not resampled to mono 48 kHz");
            await File.WriteAllBytesAsync(customUn, new byte[] { 1, 2, 3 });
            try {
                await VoiceBackchannel.PlayAsync(customUn, () => throw new Exception("invalid WAV played"), () => true,
                    pcm => { }, CancellationToken.None);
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

    private static async Task TestBundledUunAsync() {
        string path = Path.Combine(AppContext.BaseDirectory, "voice", "uun.wav");
        using var stream = File.OpenRead(path);
        var format = new AudioFormat { Format = SampleFormat.F32, Channels = 1, SampleRate = 48000 };
        using var source = new MiniAudioCodecFactory().CreateDecoder(stream, "wav", format)
            ?? throw new Exception("bundled WAV decoder unavailable");
        var original = new List<float>();
        var block = new float[960];
        int read;
        while ((read = source.Decode(block)) > 0) original.AddRange(block.AsSpan(0, read).ToArray());
        var received = new List<short>();
        var encodedPackets = new List<(uint Duration, byte[] Packet)>();
        var device = VoiceTransportTests.CreateAudioDevice();
        device.OnAudioSourceEncodedSample += (duration, packet) => encodedPackets.Add((duration, packet));
        using var decoder = OpusCodecFactory.CreateDecoder(48000, 2);
        var pcm = new short[1920];
        await VoiceBackchannel.PlayAsync(device, path, () => { }, () => true, CancellationToken.None);
        foreach (var (duration, packet) in encodedPackets) {
            if (duration != 960 || decoder.Decode(packet, pcm, 960) != 960)
                throw new Exception("invalid bundled WAV packet");
            for (int i = 0; i < pcm.Length; i += 2) received.Add(pcm[i]);
        }
        if (received.Count != ((original.Count + 959) / 960) * 960)
            throw new Exception("bundled WAV duration changed");
        double best = 0;
        for (int lag = 0; lag <= 1200; lag++) {
            double xy = 0, xx = 0, yy = 0;
            for (int i = 0; i < original.Count && i + lag < received.Count; i += 4) {
                double x = original[i], y = received[i + lag] / 32768.0;
                xy += x * y;
                xx += x * x;
                yy += y * y;
            }
            if (xx > 0 && yy > 0) best = Math.Max(best, xy / Math.Sqrt(xx * yy));
        }
        if (best < 0.65) throw new Exception("bundled WAV waveform changed unexpectedly");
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
