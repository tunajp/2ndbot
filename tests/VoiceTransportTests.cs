using System.Collections.Concurrent;
using System.Net;
using System.Reflection;
using System.Runtime.CompilerServices;
using Concentus;
using LibreMetaverse;
using SIPSorcery.Net;
using SIPSorceryMedia.Abstractions;
using _2ndbot.Commands;

internal static class VoiceTransportTests {
    public static async Task RunAsync() {
        var config = new RTCConfiguration {
            X_BindAddress = IPAddress.Loopback,
            iceServers = new List<RTCIceServer>()
        };
        using var sender = new RTCPeerConnection(config);
        using var receiver = new RTCPeerConnection(config);
        var format = new AudioFormat(111, "opus", 48000, 48000, 2,
            "minptime=10;useinbandfec=1;stereo=1;sprop-stereo=1;maxplaybackrate=48000");
        sender.addTrack(new MediaStreamTrack(format));
        receiver.addTrack(new MediaStreamTrack(format));
        var received = new ConcurrentQueue<(uint Timestamp, ushort Sequence, byte[] Payload)>();
        receiver.OnRtpPacketReceived += (_, media, packet) => {
            if (media == SDPMediaTypesEnum.audio)
                received.Enqueue((packet.Header.Timestamp, packet.Header.SequenceNumber, packet.Payload));
        };

        var offer = sender.createOffer(new RTCOfferOptions { X_WaitForIceGatheringToComplete = true });
        await sender.setLocalDescription(offer);
        if (receiver.setRemoteDescription(offer) != SetDescriptionResultEnum.OK)
            throw new Exception("loopback offer failed");
        var answer = receiver.createAnswer(new RTCAnswerOptions { X_WaitForIceGatheringToComplete = true });
        await receiver.setLocalDescription(answer);
        if (sender.setRemoteDescription(answer) != SetDescriptionResultEnum.OK)
            throw new Exception("loopback answer failed");

        var deadline = DateTime.UtcNow.AddSeconds(15);
        while ((sender.connectionState != RTCPeerConnectionState.connected ||
                receiver.connectionState != RTCPeerConnectionState.connected) && DateTime.UtcNow < deadline)
            await Task.Delay(20);
        if (sender.connectionState != RTCPeerConnectionState.connected ||
            receiver.connectionState != RTCPeerConnectionState.connected)
            throw new Exception("loopback WebRTC did not connect");

        var device = CreateAudioDevice();
        int sent = 0;
        device.OnAudioSourceEncodedSample += (duration, packet) => {
            if (sender.connectionState != RTCPeerConnectionState.connected)
                throw new Exception("loopback sender disconnected");
            Interlocked.Increment(ref sent);
            sender.SendAudio(duration, packet);
        };
        string path = Path.Combine(AppContext.BaseDirectory, "voice", "un.wav");
        await VoiceBackchannel.PlayAsync(device, path, () => { }, () => true, CancellationToken.None);
        deadline = DateTime.UtcNow.AddSeconds(3);
        while (received.Count < sent && DateTime.UtcNow < deadline) await Task.Delay(20);
        if (sent == 0 || received.Count != sent) throw new Exception("RTP audio did not reach the loopback peer");
        using var decoder = OpusCodecFactory.CreateDecoder(48000, 2);
        var pcm = new short[1920];
        long energy = 0;
        uint? previousTimestamp = null;
        ushort? previousSequence = null;
        foreach (var (timestamp, sequence, payload) in received) {
            if (previousTimestamp.HasValue && unchecked(timestamp - previousTimestamp.Value) != 960)
                throw new Exception("incorrect RTP timestamp interval");
            if (previousSequence.HasValue && unchecked((ushort)(sequence - previousSequence.Value)) != 1)
                throw new Exception("incorrect RTP sequence");
            previousTimestamp = timestamp;
            previousSequence = sequence;
            int samples = decoder.Decode(payload, pcm, 960);
            for (int i = 0; i < samples * 2; i++) energy += Math.Abs((int)pcm[i]);
        }
        if (energy == 0) throw new Exception("loopback RTP contained no audible audio");
    }

    internal static AudioDevice CreateAudioDevice() {
        // Avoid opening physical audio devices while exercising the library's real encoder and event.
        var device = (AudioDevice)RuntimeHelpers.GetUninitializedObject(typeof(AudioDevice));
        var field = typeof(AudioDevice).GetField("_audioEncoder", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new Exception("audio encoder field not found");
        field.SetValue(device, Activator.CreateInstance(field.FieldType, nonPublic: true));
        if (device.Source != null) throw new Exception("test unexpectedly opened a microphone");
        return device;
    }
}
