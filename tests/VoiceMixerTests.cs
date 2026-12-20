using _2ndbot.Commands;
using LibreMetaverse;
using SoundFlow.Abstracts;
using SoundFlow.Components;
using SoundFlow.Enums;
using SoundFlow.Structs;

internal static class VoiceMixerTests {
    public static async Task RunAsync() {
        await TestPlaybackRecoveryAsync();
        TestListenerPosition();
        TestMixerReplacement();
        await TestStereoCancellationAsync();
        var format = new AudioFormat { Format = SampleFormat.F32, Channels = 1, SampleRate = 48000 };
        var handler = new MockHandler { Mode = "openai" };
        using var http = new HttpClient(handler);
        var transcription = new VoiceTranscription(null, null, "test-key", http);
        int transcripts = 0;
        using var capture = new VoiceCapture(format, transcription, (text, _) => {
            if (text == "テスト") Interlocked.Increment(ref transcripts);
        });
        using var mixer = new Mixer(null!, format, isMasterMixer: true);
        using var source = new TestSource(format);
        mixer.AddComponent(source);
        mixer.AddAnalyzer(capture);
        var buffer = new float[960];
        for (int i = 0; i < 10; i++) {
            mixer.Process(buffer, 1);
            await Task.Delay(1);
        }
        if (handler.Calls != 0) throw new Exception("silent mixer called transcription");
        source.Speaking = true;
        for (int i = 0; i < 60; i++) {
            mixer.Process(buffer, 1);
            await Task.Delay(1);
        }
        source.Speaking = false;
        for (int i = 0; i < 70; i++) {
            mixer.Process(buffer, 1);
            await Task.Delay(1);
        }
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (Volatile.Read(ref transcripts) == 0 && DateTime.UtcNow < deadline) await Task.Delay(10);
        if (handler.Calls != 1 || transcripts != 1 ||
            !capture.Diagnostics.Contains("segments=1 api=1", StringComparison.Ordinal))
            throw new Exception("mixer audio did not reach transcription");

        mixer.RemoveAnalyzer(capture);
        long before = capture.ReceivedFrames;
        source.Speaking = true;
        mixer.Process(buffer, 1);
        await Task.Delay(20);
        if (capture.ReceivedFrames != before) throw new Exception("removed analyzer still captured audio");
    }

    private static void TestListenerPosition() {
        var camera = new AgentManager.AgentMovement.AgentCamera();
        VoiceProbe.UpdateListenerPosition(camera, new Vector3(210, 180, 400));
        if (camera.Position != new Vector3(210, 180, 401))
            throw new Exception("voice listener did not move to avatar head");
        VoiceProbe.UpdateListenerPosition(camera, new Vector3(30, 40, 50));
        if (camera.Position != new Vector3(30, 40, 51))
            throw new Exception("voice listener did not follow avatar");
    }

    private static void TestMixerReplacement() {
        var format = new AudioFormat { Format = SampleFormat.F32, Channels = 1, SampleRate = 48000 };
        using var first = new Mixer(null!, format, isMasterMixer: true);
        using var second = new Mixer(null!, format, isMasterMixer: true);
        using var third = new Mixer(null!, format, isMasterMixer: true);
        using var probe = new VoiceProbe(new GridClient(), null, null, null, null, Path.GetTempPath(),
            Array.Empty<string>(), (_, _, _) => { });
        probe.SetCaptureMixer(first);
        if (first.Analyzers.Count != 1) throw new Exception("capture was not attached");
        var original = first.Analyzers[0];
        probe.SetCaptureMixer(first);
        if (first.Analyzers.Count != 1 || !ReferenceEquals(first.Analyzers[0], original))
            throw new Exception("same mixer unnecessarily replaced capture");
        probe.SetCaptureMixer(second);
        if (first.Analyzers.Count != 0 || second.Analyzers.Count != 1 ||
            ReferenceEquals(second.Analyzers[0], original))
            throw new Exception("capture was not moved to replacement mixer");
        second.Dispose();
        probe.SetCaptureMixer(third);
        if (third.Analyzers.Count != 1) throw new Exception("disposed mixer prevented capture replacement");
        probe.Dispose();
        if (third.Analyzers.Count != 0) throw new Exception("capture remained attached after disposal");
    }

    private static async Task TestStereoCancellationAsync() {
        var format = new AudioFormat { Format = SampleFormat.F32, Channels = 2, SampleRate = 48000 };
        var handler = new MockHandler { Mode = "openai" };
        using var http = new HttpClient(handler);
        using var capture = new VoiceCapture(format, new VoiceTranscription(null, null, "test-key", http));
        for (int i = 0; i < 50; i++) {
            var stereo = new float[1920];
            for (int j = 0; j < stereo.Length; j += 2) {
                stereo[j] = 0.1f;
                stereo[j + 1] = -0.1f;
            }
            capture.Process(stereo, 2);
            await Task.Delay(2);
        }
        await Task.Delay(200);
        string diagnostics = capture.Diagnostics;
        if (handler.Calls != 0 || !diagnostics.Contains("speech=0 segments=0 api=0", StringComparison.Ordinal) ||
            !diagnostics.Contains("channels=2 input_peak=0.1 mono_peak=0 rms_max=0", StringComparison.Ordinal))
            throw new Exception("stereo cancellation was not visible in capture diagnostics");
    }

    private static async Task TestPlaybackRecoveryAsync() {
        bool running = false, active = false;
        int recreated = 0, started = 0, attached = 0;
        Action recreate = () => { recreated++; running = true; };
        Func<Task> start = () => { started++; active = true; attached++; return Task.CompletedTask; };
        Action attach = () => attached++;
        await VoiceProbe.RestorePlayback(() => running, recreate, () => active, start, attach);
        if (recreated != 1 || started != 1 || attached != 1)
            throw new Exception("closed playback device was not restored");
        running = false;
        await VoiceProbe.RestorePlayback(() => running, recreate, () => active, start, attach);
        if (recreated != 2 || started != 1 || attached != 2)
            throw new Exception("capture was not reattached after device replacement");
        active = false;
        await VoiceProbe.RestorePlayback(() => running, recreate, () => active, start, attach);
        if (recreated != 2 || started != 2 || attached != 3)
            throw new Exception("existing playback device was not started");
        running = false;
        bool failed = false;
        try {
            await VoiceProbe.RestorePlayback(() => running, () => { }, () => active, start, attach);
        } catch (InvalidOperationException) {
            failed = true;
        }
        if (!failed || started != 2 || attached != 3)
            throw new Exception("unavailable playback device was treated as restored");
    }

    private sealed class TestSource : SoundComponent {
        private int position;
        public bool Speaking { get; set; }
        public TestSource(AudioFormat format) : base(null!, format) { }
        protected override void GenerateAudio(Span<float> buffer, int channels) {
            if (!Speaking) return;
            for (int i = 0; i < buffer.Length; i++)
                buffer[i] = 0.1f * MathF.Sin(2 * MathF.PI * 500 * position++ / 48000);
        }
    }
}
