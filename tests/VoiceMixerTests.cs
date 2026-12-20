using _2ndbot.Commands;
using SoundFlow.Abstracts;
using SoundFlow.Components;
using SoundFlow.Enums;
using SoundFlow.Structs;

internal static class VoiceMixerTests {
    public static async Task RunAsync() {
        await TestPlaybackRecoveryAsync();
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
        string before = capture.Diagnostics;
        source.Speaking = true;
        mixer.Process(buffer, 1);
        await Task.Delay(20);
        if (capture.Diagnostics != before) throw new Exception("removed analyzer still captured audio");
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
