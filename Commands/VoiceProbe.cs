using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.Voice.WebRTC;
using Microsoft.Extensions.Logging;
using SIPSorceryMedia.Abstractions;

namespace _2ndbot.Commands {
    // 音声を保存せず、参加者の識別情報をログに出さない。
    public class VoiceProbe {
        private readonly GridClient client;
        private VoiceManager? voice;
        private bool started = false;
        private DateTime lastAudioLog = DateTime.MinValue;

        public VoiceProbe(GridClient client) {
            this.client = client;
        }

        public void Start() {
            if (started) return;
            started = true;
            Task.Run(async () => {
                await Task.Delay(15000);
                try {
                    voice = new VoiceManager(client, new ConsoleVoiceLogger());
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

                    voice.PeerJoined += _ => LogPeers("peer joined");
                    voice.PeerLeft += _ => LogPeers("peer left");
                    voice.PeerConnectionReady += () =>
                        Console.WriteLine("voice: peer connection ready, connected=" + voice.Connected);
                    voice.PeerConnectionClosed += () =>
                        Console.WriteLine("voice: peer connection closed");
                    voice.PeerAudioUpdated += (_, state) => {
                        if (DateTime.Now - lastAudioLog < TimeSpan.FromSeconds(30)) return;
                        lastAudioLog = DateTime.Now;
                        Console.WriteLine("voice: audio activity active=" + state.VoiceActive + " power=" + state.Power);
                    };
                    voice.OnRegionTransitionCompleted += () =>
                        Console.WriteLine("voice: region transition completed, connected=" + voice.Connected);
                    voice.OnRegionTransitionFailed += ex =>
                        Console.WriteLine("voice: region transition failed: " + ex.GetType().Name);

                    var parcel = client.Parcels.CurrentParcel;
                    Console.WriteLine("voice: region allows voice=" +
                        (client.Network.CurrentSim?.Flags.HasFlag(RegionFlags.AllowVoice) ?? false)
                        + " parcel known=" + (parcel != null && parcel.LocalID > 0)
                        + " parcel allows voice=" + (parcel?.Flags.HasFlag(ParcelFlags.AllowVoiceChat).ToString() ?? "unknown")
                        + " parcel uses estate voice=" + (parcel?.Flags.HasFlag(ParcelFlags.UseEstateVoiceChan).ToString() ?? "unknown"));
                    bool allowed = VoiceManager.IsVoiceAllowedAt(client);
                    Console.WriteLine("voice: allowed here=" + allowed);
                    if (!allowed) return;

                    bool joined = await voice.ConnectPrimaryRegionAsync();
                    Console.WriteLine("voice: connect primary region joined=" + joined
                        + " connected=" + voice.Connected
                        + " peers=" + voice.GetKnownPeers().Count);
                } catch (Exception ex) {
                    var status = Regex.Match(ex.Message, @"\bHTTP (?<code>\d{3})\b");
                    Console.WriteLine("voice: probe failed: " + ex.GetType().Name
                        + (status.Success ? " HTTP " + status.Groups["code"].Value : ""));
                }
            });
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
