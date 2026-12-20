using System;
using System.Threading;
using System.Threading.Tasks;
using LibreMetaverse;
using LibreMetaverse.Voice.WebRTC;

namespace _2ndbot.Commands {
    // WebRTCボイスに参加できるか、音声を受け取れるかを確認する（ボイス1）。
    // 受信した音声は保存しない。ログには参加成否・人数・音声の有無だけを出す。
    // マイクは常にミュートし、こちらからは音声を送らない。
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
                // ログイン直後はリージョン情報が揃っていないことがあるので少し待つ。
                await Task.Delay(15000);
                try {
                    voice = new VoiceManager(client, new ConsoleVoiceLogger());
                    voice.PeerJoined += _ => LogPeers("peer joined");
                    voice.PeerLeft += _ => LogPeers("peer left");
                    voice.PeerAudioUpdated += (_, state) => {
                        // 音声が来ていることだけを、間隔を空けてログに残す。
                        if (DateTime.Now - lastAudioLog < TimeSpan.FromSeconds(30)) return;
                        lastAudioLog = DateTime.Now;
                        Console.WriteLine("voice: audio activity active=" + state.VoiceActive + " power=" + state.Power);
                    };
                    voice.OnRegionTransitionCompleted += () =>
                        Console.WriteLine("voice: region transition completed, connected=" + voice.Connected);
                    voice.OnRegionTransitionFailed += ex =>
                        Console.WriteLine("voice: region transition failed: " + ex.Message);

                    bool allowed = VoiceManager.IsVoiceAllowedAt(client);
                    Console.WriteLine("voice: allowed here=" + allowed
                        + " sim=" + (client.Network.CurrentSim?.Name ?? "?"));
                    if (!allowed) return;

                    // 診断: 参加処理の間、SDPが入る瞬間を捕まえる。
                    var poll = Task.Run(async () => {
                        for (int i = 0; i < 100; i++) {
                            string cur = voice.SdpLocal ?? "";
                            if (cur.Length > 0) {
                                Console.WriteLine("voice: sdp captured length=" + cur.Length);
                                foreach (string line in cur.Split('\n')) {
                                    string t = line.Trim();
                                    if (t.Length == 0) continue;
                                    if (t.StartsWith("a=candidate:")) {
                                        string[] parts = t.Split(' ');
                                        Console.WriteLine("voice: sdp candidate typ=" + (parts.Length > 7 ? parts[7] : "?"));
                                    } else if (t.StartsWith("a=fingerprint") || t.StartsWith("a=ice-ufrag") || t.StartsWith("a=ice-pwd") || t.StartsWith("o=")) {
                                        Console.WriteLine("voice: sdp line " + t.Split(':')[0].Split('=')[0] + "=(hidden)");
                                    } else {
                                        Console.WriteLine("voice: sdp " + t);
                                    }
                                }
                                return;
                            }
                            await Task.Delay(100);
                        }
                        Console.WriteLine("voice: sdp never captured");
                    });
                    bool joined = await voice.ConnectPrimaryRegionAsync();
                    Console.WriteLine("voice: connect primary region joined=" + joined
                        + " connected=" + voice.Connected
                        + " peers=" + voice.GetKnownPeers().Count);
                } catch (Exception ex) {
                    Console.WriteLine("voice: probe failed: " + ex.GetType().Name + ": " + ex.Message);
                    // 診断: SDPに含まれる候補の種類だけを出す（IPアドレス自体は出さない）。
                    try {
                        string sdp = voice?.SdpLocal ?? "";
                        if (sdp.Length == 0 && voice != null) {
                            var f = voice.GetType().GetField("_primarySession",
                                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                            object? sess = f?.GetValue(voice);
                            Console.WriteLine("voice: primary session present=" + (sess != null));
                            if (sess != null) {
                                foreach (var prop in sess.GetType().GetProperties(
                                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)) {
                                    if (prop.Name.ToLower().Contains("sdp"))
                                        Console.WriteLine("voice: session " + prop.Name + " length=" + (prop.GetValue(sess)?.ToString()?.Length ?? 0));
                                }
                            }
                        }
                        int host = 0, srflx = 0, relay = 0, other = 0;
                        foreach (string line in sdp.Split('\n')) {
                            if (!line.StartsWith("a=candidate:")) continue;
                            if (line.Contains(" typ host")) host++;
                            else if (line.Contains(" typ srflx")) srflx++;
                            else if (line.Contains(" typ relay")) relay++;
                            else other++;
                        }
                        foreach (string line in sdp.Split('\n')) {
                            string t = line.Trim();
                            if (t.Length == 0) continue;
                            // IPアドレスと候補の詳細は伏せて、行の種類だけ出す。
                            string kind = t.Split(' ')[0];
                            if (kind.StartsWith("a=candidate")) kind = "a=candidate";
                            Console.WriteLine("voice: sdp line " + kind);
                        }
                        Console.WriteLine("voice: sdp candidates host=" + host + " srflx=" + srflx
                            + " relay=" + relay + " other=" + other + " sdpLength=" + sdp.Length);
                    } catch (Exception dex) {
                        Console.WriteLine("voice: sdp diagnostics failed: " + dex.Message);
                    }
                }
            });
        }

        private void LogPeers(string what) {
            try {
                Console.WriteLine("voice: " + what + ", peers=" + (voice?.GetKnownPeers().Count ?? 0));
            } catch {
                // ログのためだけなので失敗しても何もしない。
            }
        }
    }

    // ライブラリ内部のログをそのまま出す（診断用）。
    public class ConsoleVoiceLogger : IVoiceLogger {
        public void Log(string message, Microsoft.Extensions.Logging.LogLevel level, GridClient client)
            => Console.WriteLine("voice-lib [" + level + "] " + message);
        public void Info(string message, GridClient client) => Log(message, Microsoft.Extensions.Logging.LogLevel.Information, client);
        public void Warn(string message, GridClient client) => Log(message, Microsoft.Extensions.Logging.LogLevel.Warning, client);
        public void Debug(string message, GridClient client) => Log(message, Microsoft.Extensions.Logging.LogLevel.Debug, client);
        public void Error(string message, GridClient client) => Log(message, Microsoft.Extensions.Logging.LogLevel.Error, client);
    }
}
