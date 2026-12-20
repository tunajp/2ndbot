using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.Voice.WebRTC;
using Microsoft.Extensions.Logging;
using SIPSorceryMedia.Abstractions;
using SoundFlow.Components;

namespace _2ndbot.Commands {
    // 音声を保存せず、参加者の識別情報をログに出さない。
    public class VoiceProbe : IDisposable {
        private readonly GridClient client;
        private readonly VoiceTranscription transcription;
        private readonly VoiceBackchannel backchannel;
        private readonly VoiceDecisionClient? decision;
        private readonly Action<string, VoiceDecision?, CancellationToken> onTranscript;
        private static readonly HttpClient decisionHttp = new HttpClient();
        private readonly object captureLock = new object();
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private Mixer? mixer;
        private VoiceCapture? capture;
        private volatile bool disposed;
        private VoiceManager? voice;
        private bool started = false;
        private DateTime lastAudioLog = DateTime.MinValue;
        private int playbackRecoveryPending;
        private long lastPlaybackRecovery = -10000;
        private int joinInProgress;
        private DateTime lastJoinAttempt = DateTime.MinValue;
        private bool? lastAllowed;
        private int lastParcelLocalId = -1;
        private UUID lastSimId = UUID.Zero;

        internal VoiceProbe(GridClient client, string? geminiKey, string? geminiModel, string? openaiKey,
            string? openaiModel, string botDirectory, IEnumerable<string> botNames,
            Action<string, VoiceDecision?, CancellationToken> onTranscript) {
            this.client = client;
            this.onTranscript = onTranscript;
            string[] names = botNames.ToArray();
            transcription = new VoiceTranscription(geminiKey, geminiModel, openaiKey, vocabulary: names);
            if (!string.IsNullOrWhiteSpace(geminiKey))
                decision = new VoiceDecisionClient(geminiKey, names, decisionHttp);
            var classifier = new VoiceBackchannelClassifier(geminiKey, geminiModel, openaiKey, openaiModel);
            backchannel = new VoiceBackchannel(botDirectory, AppContext.BaseDirectory, classifier.ClassifyAsync,
                () => !disposed && voice?.Connected == true,
                async (name, path, started, token) => {
                    var current = voice;
                    if (current == null || !current.Connected) {
                        Console.WriteLine("voice: backchannel unavailable (not connected)");
                        return;
                    }
                    if (current.AudioDevice.Source?.IsAudioSourcePaused() != true) {
                        Console.WriteLine("voice: backchannel unavailable (microphone not paused)");
                        return;
                    }
                    await VoiceBackchannel.PlayAsync(current.AudioDevice, path, started,
                        () => !disposed && current.Connected && current.AudioDevice.Source?.IsAudioSourcePaused() == true, token);
                });
        }

        public void Start() {
            if (started) return;
            started = true;
            Task.Run(async () => {
                await Task.Delay(15000);
                try {
                    lock (captureLock) {
                        if (disposed) return;
                        voice = new VoiceManager(client, new ConsoleVoiceLogger());
                    }
                    var source = voice.AudioDevice.Source;
                    if (source == null) {
                        Console.WriteLine("voice: audio source is unavailable");
                        return;
                    }
                    await source.PauseAudio();
                    if (!source.IsAudioSourcePaused()) {
                        Console.WriteLine("voice: audio source could not be muted");
                        return;
                    }

                    if (!RestrictToOpus(source)) {
                        Console.WriteLine("voice: audio source does not advertise exactly one Opus format");
                        return;
                    }
                    Console.WriteLine("voice: audio source restricted to Opus");

                    try { System.IO.Directory.CreateDirectory(backchannel.BotVoiceDirectory); }
                    catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException) {
                        Console.WriteLine("voice: backchannel directory unavailable: " + ex.GetType().Name);
                    }
                    if (transcription.Enabled) {
                        voice.AudioDevice.OnPlaybackActiveChanged += OnPlaybackActiveChanged;
                        if (voice.AudioDevice.EndPoint?.PlaybackDevice?.MasterMixer != null)
                            OnPlaybackActiveChanged(true);
                    } else {
                        Console.WriteLine("voice: transcription disabled (no API key)");
                    }
                    voice.PeerJoined += _ => LogPeers("peer joined");
                    voice.PeerLeft += _ => LogPeers("peer left");
                    voice.PeerConnectionReady += () => {
                        Console.WriteLine("voice: peer connection ready, connected=" + voice.Connected);
                        EnsureTranscriptionPlayback();
                    };
                    voice.PeerConnectionClosed += () =>
                        Console.WriteLine("voice: peer connection closed");
                    voice.PeerAudioUpdated += (_, state) => {
                        if (transcription.Enabled && state.VoiceActive == true)
                            EnsureTranscriptionPlayback();
                        if (DateTime.Now - lastAudioLog < TimeSpan.FromSeconds(30)) return;
                        lastAudioLog = DateTime.Now;
                        Console.WriteLine("voice: audio activity active=" + state.VoiceActive + " power=" + state.Power);
                        if (transcription.Enabled && state.VoiceActive == true) {
                            lock (captureLock) {
                                Console.WriteLine("voice: capture " + (capture?.Diagnostics ?? "unavailable"));
                            }
                        }
                    };
                    voice.OnRegionTransitionCompleted += () =>
                        Console.WriteLine("voice: region transition completed, connected=" + voice.Connected);
                    voice.OnRegionTransitionFailed += ex =>
                        Console.WriteLine("voice: region transition failed: " + ex.GetType().Name);

                    // ログイン時にボイス不可の区画にいても、移動後に参加できるよう見守り続ける。
                    _ = TrackListenerAsync(lifetime.Token);
                    await WatchVoiceAsync(lifetime.Token);
                } catch (Exception ex) {
                    var status = Regex.Match(ex.Message, @"\bHTTP (?<code>\d{3})\b");
                    Console.WriteLine("voice: probe failed: " + ex.GetType().Name
                        + (status.Success ? " HTTP " + status.Groups["code"].Value : ""));
                } finally {
                    if (disposed) voice?.Disconnect();
                }
            });
        }

        // 区画・シム・ボイス可否の状態変化を見て参加・離脱する。
        // 状態が変わらない間はログを出さず、参加失敗時の再試行だけ間隔を空ける。
        private async Task WatchVoiceAsync(CancellationToken cancellationToken) {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
            try {
                do {
                    if (disposed) return;
                    var current = voice;
                    if (current == null) continue;
                    var parcel = client.Parcels.CurrentParcel;
                    bool parcelKnown = parcel != null && parcel.LocalID > 0;
                    bool allowed = parcelKnown && VoiceManager.IsVoiceAllowedAt(client);
                    UUID simId = client.Network.CurrentSim?.ID ?? UUID.Zero;
                    int parcelId = parcelKnown ? parcel!.LocalID : 0;
                    bool stateChanged = lastAllowed != allowed
                        || lastParcelLocalId != parcelId || lastSimId != simId;
                    if (stateChanged) {
                        lastAllowed = allowed;
                        lastParcelLocalId = parcelId;
                        lastSimId = simId;
                        Console.WriteLine("voice: region allows voice=" +
                            (client.Network.CurrentSim?.Flags.HasFlag(RegionFlags.AllowVoice) ?? false)
                            + " parcel known=" + parcelKnown
                            + " parcel allows voice=" + (parcel?.Flags.HasFlag(ParcelFlags.AllowVoiceChat).ToString() ?? "unknown")
                            + " parcel uses estate voice=" + (parcel?.Flags.HasFlag(ParcelFlags.UseEstateVoiceChan).ToString() ?? "unknown"));
                        Console.WriteLine("voice: allowed here=" + allowed
                            + " connected=" + current.Connected);
                    }
                    if (current.Connected) {
                        if (parcelKnown && !allowed) {
                            Console.WriteLine("voice: disconnecting (voice not allowed here)");
                            current.Disconnect();
                        }
                        continue;
                    }
                    if (ShouldAttemptJoin(allowed, joinInProgress == 1,
                            lastJoinAttempt, DateTime.Now, stateChanged))
                        _ = TryJoinVoiceAsync(current);
                } while (await timer.WaitForNextTickAsync(cancellationToken));
            } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            }
        }

        internal static bool ShouldAttemptJoin(bool allowed, bool joinInProgress,
            DateTime lastAttempt, DateTime now, bool stateChanged) {
            if (!allowed || joinInProgress) return false;
            return stateChanged || now - lastAttempt >= TimeSpan.FromSeconds(30);
        }

        private async Task TryJoinVoiceAsync(VoiceManager current) {
            if (Interlocked.CompareExchange(ref joinInProgress, 1, 0) != 0) return;
            lastJoinAttempt = DateTime.Now;
            try {
                bool joined = await current.ConnectPrimaryRegionAsync();
                if (disposed) {
                    current.Disconnect();
                    return;
                }
                Console.WriteLine("voice: connect primary region joined=" + joined
                    + " connected=" + current.Connected
                    + " peers=" + current.GetKnownPeers().Count);
                if (current.Connected) EnsureTranscriptionPlayback();
            } catch (Exception ex) {
                var status = Regex.Match(ex.Message, @"\bHTTP (?<code>\d{3})\b");
                Console.WriteLine("voice: join failed: " + ex.GetType().Name
                    + (status.Success ? " HTTP " + status.Groups["code"].Value : ""));
            } finally {
                Interlocked.Exchange(ref joinInProgress, 0);
            }
        }

        private async Task TrackListenerAsync(CancellationToken cancellationToken) {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
            try {
                do {
                    lock (captureLock) {
                        if (disposed) return;
                        if (client.Network.CurrentSim != null)
                            UpdateListenerPosition(client.Self.Movement.Camera, client.Self.SimPosition);
                    }
                } while (await timer.WaitForNextTickAsync(cancellationToken));
            } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            } catch (Exception ex) {
                Console.WriteLine("voice: listener tracking failed: " + ex.GetType().Name);
            }
        }

        internal static void UpdateListenerPosition(AgentManager.AgentMovement.AgentCamera camera, Vector3 position) {
            camera.Position = position + new Vector3(0, 0, 1);
        }

        private void EnsureTranscriptionPlayback() {
            var current = voice;
            if (disposed || !transcription.Enabled || current?.Connected != true) return;
            if (current.AudioDevice.PlaybackActive && current.AudioDevice.EndPoint?.PlaybackDevice?.IsRunning == true) {
                OnPlaybackActiveChanged(true);
                return;
            }
            if (Interlocked.CompareExchange(ref playbackRecoveryPending, 1, 0) != 0) return;
            long now = Environment.TickCount64;
            if (now - Interlocked.Read(ref lastPlaybackRecovery) < 10000) {
                Interlocked.Exchange(ref playbackRecoveryPending, 0);
                return;
            }
            Interlocked.Exchange(ref lastPlaybackRecovery, now);
            _ = Task.Run(async () => {
                try {
                    Task start;
                    lock (captureLock) {
                        if (disposed || !ReferenceEquals(voice, current) || !current.Connected) return;
                        var device = current.AudioDevice;
                        start = RestorePlayback(
                            () => device.EndPoint?.PlaybackDevice?.IsRunning == true,
                            () => {
                                Console.WriteLine("voice: restoring playback device");
                                device.SetPlaybackDevice(device.PlaybackDevice.name);
                            },
                            () => device.PlaybackActive,
                            () => device.StartPlaybackAsync(),
                            () => OnPlaybackActiveChanged(true));
                    }
                    await start;
                    if (disposed) {
                        await current.AudioDevice.StopPlaybackAsync();
                        return;
                    }
                    lock (captureLock) {
                        if (!disposed && ReferenceEquals(voice, current) && current.Connected &&
                            (!current.AudioDevice.PlaybackActive ||
                             current.AudioDevice.EndPoint?.PlaybackDevice?.IsRunning != true || capture == null))
                            Console.WriteLine("voice: transcription playback recovery failed");
                    }
                } catch (Exception ex) {
                    Console.WriteLine("voice: transcription playback recovery failed: " + ex.GetType().Name);
                } finally {
                    Interlocked.Exchange(ref playbackRecoveryPending, 0);
                }
            });
        }

        internal static Task RestorePlayback(Func<bool> running, Action recreate, Func<bool> active,
            Func<Task> start, Action attach) {
            if (!running()) recreate();
            if (!running()) throw new InvalidOperationException("Playback device unavailable.");
            if (!active()) return start();
            attach();
            return Task.CompletedTask;
        }

        private void OnPlaybackActiveChanged(bool active) {
            lock (captureLock) {
                if (disposed) return;
                var nextMixer = active ? voice?.AudioDevice.EndPoint?.PlaybackDevice?.MasterMixer : null;
                if (active && nextMixer == null)
                    Console.WriteLine("voice: transcription unavailable (no playback device)");
                SetCaptureMixer(nextMixer);
            }
        }

        internal void SetCaptureMixer(Mixer? nextMixer) {
            lock (captureLock) {
                if (disposed) return;
                if (nextMixer != null && !nextMixer.IsDisposed && ReferenceEquals(mixer, nextMixer)) return;
                DetachCapture();
                if (nextMixer != null) {
                    try {
                        capture = new VoiceCapture(nextMixer.Format, transcription, (text, token) => {
                            _ = HandleTranscriptAsync(text, token);
                        });
                        nextMixer.AddAnalyzer(capture);
                        mixer = nextMixer;
                        Console.WriteLine("voice: transcription listening rate=" + nextMixer.Format.SampleRate +
                            " channels=" + nextMixer.Format.Channels + " samples=float32");
                    } catch (Exception ex) {
                        capture?.Dispose();
                        capture = null;
                        Console.WriteLine("voice: transcription setup failed: " + ex.GetType().Name);
                    }
                }
            }
        }

        private async Task HandleTranscriptAsync(string text, CancellationToken token) {
            VoiceDecision? result = null;
            if (decision != null) {
                try {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(8));
                    result = await decision.DecideAsync(text, timeout.Token);
                    _ = backchannel.HandleSelectedAsync(text, result.Backchannel, token);
                } catch (OperationCanceledException) when (token.IsCancellationRequested) {
                    return;
                } catch (OperationCanceledException) {
                    Console.WriteLine("voice: decision timed out; backchannel suppressed");
                } catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException
                    or InvalidOperationException or FormatException or KeyNotFoundException) {
                    Console.WriteLine("voice: decision failed: " + ex.GetType().Name + "; backchannel suppressed");
                }
            } else {
                _ = backchannel.HandleAsync(text, token);
            }
            if (!disposed && !token.IsCancellationRequested && voice?.Connected == true)
                onTranscript(text, result, token);
            else
                Console.WriteLine("voice: reply unavailable (voice disconnected or cancelled)");
        }

        private void DetachCapture() {
            if (mixer != null && capture != null && !mixer.IsDisposed) {
                try { mixer.RemoveAnalyzer(capture); }
                catch (ObjectDisposedException) { Console.WriteLine("voice: playback mixer already disposed"); }
            }
            capture?.Dispose();
            mixer = null;
            capture = null;
        }

        public void Dispose() {
            lock (captureLock) {
                if (disposed) return;
                disposed = true;
                lifetime.Cancel();
                DetachCapture();
            }
            voice?.Disconnect();
            lifetime.Dispose();
        }

        internal static bool RestrictToOpus(IAudioSource source) {
            source.RestrictFormats(format =>
                string.Equals(format.FormatName, "opus", StringComparison.OrdinalIgnoreCase));
            var formats = source.GetAudioSourceFormats();
            return formats.Count == 1 && string.Equals(formats[0].FormatName, "opus", StringComparison.OrdinalIgnoreCase);
        }

        private void LogPeers(string what) {
            Console.WriteLine("voice: " + what + ", peers=" + (voice?.GetKnownPeers().Count ?? 0));
        }
    }

    // ライブラリのメッセージには参加者や capability URL が含まれ得る。
    public class ConsoleVoiceLogger : IVoiceLogger {
        public void Log(string message, LogLevel level, GridClient? client = null) {
            if (level < LogLevel.Warning) return;
            var status = Regex.Match(message, @"\bHTTP (?<code>\d{3})\b");
            Console.WriteLine("voice: library " + level
                + (status.Success ? " HTTP " + status.Groups["code"].Value : " (details withheld)"));
        }
        public void Info(string message, GridClient? client = null) => Log(message, LogLevel.Information, client);
        public void Warn(string message, GridClient? client = null) => Log(message, LogLevel.Warning, client);
        public void Debug(string message, GridClient? client = null) => Log(message, LogLevel.Debug, client);
        public void Error(string message, GridClient? client = null) => Log(message, LogLevel.Error, client);
    }
}
