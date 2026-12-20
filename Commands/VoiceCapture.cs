using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using SoundFlow.Abstracts;
using SoundFlow.Components;
using SoundFlow.Structs;

namespace _2ndbot.Commands {
    // The playback mixer contains only audio routed through this SoundFlow device.
    internal sealed class VoiceCapture : AudioAnalyzer, IDisposable {
        private readonly record struct Frame(float[] Samples, int Channels);
        private readonly Channel<Frame> frames = Channel.CreateBounded<Frame>(new BoundedChannelOptions(64) {
            SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait
        });
        private readonly Channel<byte[]> clips = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(2) {
            SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.Wait
        });
        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        private readonly VoiceTranscription transcription;
        private readonly Action<string, CancellationToken>? onTranscript;
        private int droppedFrames;
        private int disposed;
        private long receivedFrames;
        private long signalFrames;
        private long speechFrames;
        private long segments;
        private long apiCalls;
        private readonly object levelLock = new object();
        private int frameChannels;
        private double inputPeak;
        private double monoPeak;
        private double maxRms;

        public VoiceCapture(AudioFormat format, VoiceTranscription transcription,
            Action<string, CancellationToken>? onTranscript = null) : base(format) {
            if (format.SampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(format));
            this.transcription = transcription;
            this.onTranscript = onTranscript;
            _ = ProcessFramesAsync();
            _ = ProcessClipsAsync();
        }

        protected override void Analyze(ReadOnlySpan<float> buffer, int channels) {
            if (Volatile.Read(ref disposed) != 0 || channels <= 0 || buffer.IsEmpty) return;
            Interlocked.Increment(ref receivedFrames);
            var copy = buffer.ToArray();
            if (!frames.Writer.TryWrite(new Frame(copy, channels))) {
                Array.Clear(copy);
                Interlocked.Increment(ref droppedFrames);
            }
        }

        private async Task ProcessFramesAsync() {
            var detector = new VoiceActivityDetector(Format, energyThreshold: 0.00001f) {
                HangoverTimeMs = 50
            };
            var segmenter = new VoiceSegmenter(Format.SampleRate);
            try {
                await foreach (var frame in frames.Reader.ReadAllAsync(cancellation.Token)) {
                    if (Interlocked.Exchange(ref droppedFrames, 0) > 0) {
                        Console.WriteLine("voice: audio frames dropped; discarding incomplete segment");
                        segmenter.Reset();
                    }
                    try {
                        double inputMax = 0, monoMax = 0, sumSquares = 0;
                        int count = 0;
                        for (int i = 0; i + frame.Channels <= frame.Samples.Length; i += frame.Channels) {
                            double sum = 0;
                            for (int channel = 0; channel < frame.Channels; channel++) {
                                float sample = frame.Samples[i + channel];
                                inputMax = Math.Max(inputMax, Math.Abs(sample));
                                sum += sample;
                            }
                            double mono = sum / frame.Channels;
                            monoMax = Math.Max(monoMax, Math.Abs(mono));
                            sumSquares += mono * mono;
                            count++;
                        }
                        if (inputMax > 0) Interlocked.Increment(ref signalFrames);
                        lock (levelLock) {
                            frameChannels = frame.Channels;
                            inputPeak = Math.Max(inputPeak, inputMax);
                            monoPeak = Math.Max(monoPeak, monoMax);
                            if (count > 0) maxRms = Math.Max(maxRms, Math.Sqrt(sumSquares / count));
                        }
                        detector.Process(frame.Samples, frame.Channels);
                        if (detector.IsVoiceActive) Interlocked.Increment(ref speechFrames);
                        foreach (var clip in segmenter.Add(frame.Samples, frame.Channels, detector.IsVoiceActive)) {
                            Interlocked.Increment(ref segments);
                            if (cancellation.IsCancellationRequested) {
                                Array.Clear(clip);
                            } else if (!clips.Writer.TryWrite(clip)) {
                                Array.Clear(clip);
                                Console.WriteLine("voice: transcription queue full; segment dropped");
                            } else {
                                Console.WriteLine("voice: audio segment ready");
                            }
                        }
                    } finally {
                        Array.Clear(frame.Samples);
                    }
                }
            } catch (OperationCanceledException) when (cancellation.IsCancellationRequested) {
            } catch (Exception ex) {
                Console.WriteLine("voice: audio processing failed: " + ex.GetType().Name);
            } finally {
                segmenter.Reset();
                while (frames.Reader.TryRead(out var remaining)) Array.Clear(remaining.Samples);
                clips.Writer.TryComplete();
            }
        }

        private async Task ProcessClipsAsync() {
            try {
                await foreach (var clip in clips.Reader.ReadAllAsync(cancellation.Token)) {
                    try {
                        Interlocked.Increment(ref apiCalls);
                        Console.WriteLine("voice: transcription API request");
                        string text = await transcription.TranscribeAsync(clip, cancellation.Token);
                        if (!string.IsNullOrWhiteSpace(text)) {
                            Console.WriteLine("voice: transcript: " + text.Replace('\r', ' ').Replace('\n', ' '));
                            onTranscript?.Invoke(text, cancellation.Token);
                        }
                    } catch (OperationCanceledException) when (cancellation.IsCancellationRequested) {
                        break;
                    } catch (HttpRequestException ex) {
                        Console.WriteLine("voice: transcription HTTP error" +
                            (ex.StatusCode.HasValue ? " " + (int)ex.StatusCode.Value : ""));
                    } catch (Exception ex) {
                        Console.WriteLine("voice: transcription failed: " + ex.GetType().Name);
                    } finally {
                        Array.Clear(clip);
                    }
                }
            } catch (OperationCanceledException) when (cancellation.IsCancellationRequested) {
            } finally {
                while (clips.Reader.TryRead(out var remaining)) Array.Clear(remaining);
            }
        }

        internal string Diagnostics {
            get {
                lock (levelLock) {
                    string levels = " channels=" + frameChannels +
                        " input_peak=" + inputPeak.ToString("G5", CultureInfo.InvariantCulture) +
                        " mono_peak=" + monoPeak.ToString("G5", CultureInfo.InvariantCulture) +
                        " rms_max=" + maxRms.ToString("G5", CultureInfo.InvariantCulture);
                    inputPeak = monoPeak = maxRms = 0;
                    return "frames=" + Interlocked.Read(ref receivedFrames) +
                        " signal=" + Interlocked.Read(ref signalFrames) +
                        " speech=" + Interlocked.Read(ref speechFrames) +
                        " segments=" + Interlocked.Read(ref segments) +
                        " api=" + Interlocked.Read(ref apiCalls) + levels;
                }
            }
        }

        internal long ReceivedFrames => Interlocked.Read(ref receivedFrames);

        public void Dispose() {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            frames.Writer.TryComplete();
            cancellation.Cancel();
        }
    }

    internal sealed class VoiceSegmenter {
        private readonly int rate;
        private readonly int maxSamples;
        private readonly int silenceLimit;
        private readonly int minVoice;
        private readonly short[] preRoll;
        private int preRollStart;
        private int preRollCount;
        private readonly List<short> segment = new List<short>();
        private int voiceSamples;
        private int silentSamples;

        public VoiceSegmenter(int rate) {
            if (rate <= 0) throw new ArgumentOutOfRangeException(nameof(rate));
            this.rate = rate;
            maxSamples = rate * 15;
            silenceLimit = rate * 8 / 10;
            minVoice = rate / 5;
            preRoll = new short[Math.Max(1, rate / 4)];
        }

        public IEnumerable<byte[]> Add(float[] samples, int channels, bool active) {
            var completed = new List<byte[]>();
            for (int i = 0; i + channels <= samples.Length; i += channels) {
                float sum = 0;
                for (int c = 0; c < channels; c++) sum += samples[i + c];
                short sample = (short)(Math.Clamp(sum / channels, -1f, 1f) * short.MaxValue);
                if (segment.Count == 0 && !active) {
                    if (preRollCount < preRoll.Length) {
                        preRoll[(preRollStart + preRollCount++) % preRoll.Length] = sample;
                    } else {
                        preRoll[preRollStart] = sample;
                        preRollStart = (preRollStart + 1) % preRoll.Length;
                    }
                    continue;
                }
                if (segment.Count == 0) {
                    for (int p = 0; p < preRollCount; p++)
                        segment.Add(preRoll[(preRollStart + p) % preRoll.Length]);
                    Array.Clear(preRoll);
                    preRollStart = preRollCount = 0;
                }
                segment.Add(sample);
                if (active) { voiceSamples++; silentSamples = 0; }
                else silentSamples++;
                if (segment.Count >= maxSamples || silentSamples >= silenceLimit) {
                    if (voiceSamples >= minVoice) completed.Add(ToWav());
                    Reset();
                }
            }
            return completed;
        }

        public void Reset() {
            CollectionsMarshal.AsSpan(segment).Clear();
            segment.Clear();
            Array.Clear(preRoll);
            preRollStart = preRollCount = 0;
            voiceSamples = 0;
            silentSamples = 0;
        }

        private byte[] ToWav() {
            int size = segment.Count * sizeof(short);
            var wav = new byte[44 + size];
            "RIFF"u8.CopyTo(wav);
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(4), 36 + size);
            "WAVEfmt "u8.CopyTo(wav.AsSpan(8));
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(16), 16);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(20), 1);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(22), 1);
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(24), rate);
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(28), rate * 2);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(32), 2);
            BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(34), 16);
            "data"u8.CopyTo(wav.AsSpan(36));
            BinaryPrimitives.WriteInt32LittleEndian(wav.AsSpan(40), size);
            for (int i = 0; i < segment.Count; i++)
                BinaryPrimitives.WriteInt16LittleEndian(wav.AsSpan(44 + i * 2), segment[i]);
            return wav;
        }
    }
}
