using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;
using _2ndbot.Commands;
using SoundFlow.Components;
using SoundFlow.Structs;

internal static class VoiceTranscriptionTests {
    // テスト用のWAV (1秒の発話) を作る
    internal static byte[] MakeWav() {
        var segmenter = new VoiceSegmenter(48000);
        segmenter.Add(Enumerable.Repeat(0.1f, 48000).ToArray(), 1, true);
        return segmenter.Add(new float[48000], 1, false).First();
    }

    public static async Task RunAsync() {

const int rate = 48000;
var segmenter = new VoiceSegmenter(rate);
var silence = new float[rate];
if (segmenter.Add(silence, 1, false).Any()) throw new Exception("silence created a clip");
var speech = Enumerable.Repeat(0.1f, rate).ToArray();
if (segmenter.Add(speech, 1, true).Any()) throw new Exception("speech ended early");
var clips = segmenter.Add(silence, 1, false).ToArray();
if (clips.Length != 1) throw new Exception("speech was not segmented");
var wav = clips[0];
if (System.Text.Encoding.ASCII.GetString(wav, 0, 4) != "RIFF" ||
    BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24)) != rate ||
    BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40)) != wav.Length - 44 ||
    wav.Length > 44 + rate * 15 * 2)
    throw new Exception("invalid WAV");
if (segmenter.Add(silence, 1, false).Any()) throw new Exception("silence created a second clip");

segmenter = new VoiceSegmenter(rate);
if (segmenter.Add(new float[rate / 8], 1, true).Any() ||
    segmenter.Add(new float[rate * 9 / 10], 1, false).Any() ||
    segmenter.Add(new float[rate / 8], 1, true).Any())
    throw new Exception("short fragments were not merged");
clips = segmenter.Add(silence, 1, false).ToArray();
if (clips.Length != 1) throw new Exception("merged fragments did not produce one clip");

segmenter = new VoiceSegmenter(rate);
if (segmenter.Add(new float[rate / 10], 1, true).Any() ||
    segmenter.Add(silence, 1, false).Any())
    throw new Exception("short noise burst created a clip");

segmenter = new VoiceSegmenter(rate);
clips = segmenter.Add(Enumerable.Repeat(0.1f, rate * 31).ToArray(), 1, true).ToArray();
if (clips.Length != 2 || clips.Any(c => c.Length != 44 + rate * 15 * 2))
    throw new Exception("continuous speech exceeded the duration limit");

var detector = new VoiceActivityDetector(AudioFormat.Broadcast, energyThreshold: 0.00001f);
for (int i = 0; i < 10; i++) detector.Process(new float[960], 1);
if (detector.IsVoiceActive) throw new Exception("silence triggered VAD");
for (int i = 0; i < 10; i++) {
    var tone = Enumerable.Range(0, 960).Select(n => 0.1f * MathF.Sin(2 * MathF.PI * 500 * (n + 960 * i) / rate)).ToArray();
    detector.Process(tone, 1);
}
if (!detector.IsVoiceActive) throw new Exception("VAD did not detect test signal");

var handler = new MockHandler();
using var http = new HttpClient(handler);
var disabled = new VoiceTranscription(null, null, null, http);
if (disabled.Enabled || handler.Calls != 0) throw new Exception("missing keys must disable transcription");
var gemini = new VoiceTranscription("test-key", "flash-ignored", null, http, new[] { "BOT" });
handler.Mode = "gemini";
var result = await gemini.TranscribeAsync(wav, CancellationToken.None);
if (result != "テスト" || handler.Calls != 2) throw new Exception("Gemini fallback failed");
foreach (var status in new[] { HttpStatusCode.TooManyRequests, HttpStatusCode.ServiceUnavailable }) {
    handler.Calls = 0;
    handler.GeminiStatus = status;
    if (await gemini.TranscribeAsync(wav, CancellationToken.None) != "テスト" || handler.Calls != 2)
        throw new Exception("Gemini retryable status did not fall back");
}
handler.Calls = 0;
handler.GeminiStatus = HttpStatusCode.BadRequest;
try {
    await gemini.TranscribeAsync(wav, CancellationToken.None);
    throw new Exception("Gemini non-retryable status accepted");
} catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.BadRequest) { }
if (handler.Calls != 1) throw new Exception("Gemini fell back on non-retryable status");
handler.Calls = 0;
handler.GeminiStatus = HttpStatusCode.ServiceUnavailable;
handler.FailBoth = true;
try {
    await gemini.TranscribeAsync(wav, CancellationToken.None);
    throw new Exception("unavailable transcription models accepted");
} catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.ServiceUnavailable) { }
if (handler.Calls != 2) throw new Exception("transcription used a non-dedicated model");
handler.FailBoth = false;
handler.Calls = 0;
handler.Mode = "openai";
var openai = new VoiceTranscription(null, null, "test-key", http);
result = await openai.TranscribeAsync(wav, CancellationToken.None);
if (result != "テスト" || handler.Calls != 1) throw new Exception("OpenAI transcription failed");

handler.Calls = 0;
int notified = 0;
using (var capture = new VoiceCapture(AudioFormat.Broadcast, openai, (text, token) => {
    if (text == "テスト") Interlocked.Increment(ref notified);
})) {
    for (int i = 0; i < 10; i++) capture.Process(new float[960], 1);
    await Task.Delay(100);
    if (handler.Calls != 0) throw new Exception("silence called transcription API");
    for (int i = 0; i < 3; i++) {
        var noise = Enumerable.Range(0, 960).Select(n => 0.1f * MathF.Sin(2 * MathF.PI * 500 * (n + 960 * i) / rate)).ToArray();
        capture.Process(noise, 1);
        await Task.Delay(1);
    }
    for (int i = 0; i < 70; i++) {
        capture.Process(new float[960], 1);
        await Task.Delay(1);
    }
    await Task.Delay(100);
    if (handler.Calls != 0) throw new Exception("short noise burst called transcription API");
    for (int i = 0; i < 60; i++) {
        var tone = Enumerable.Range(0, 960).Select(n => 0.1f * MathF.Sin(2 * MathF.PI * 500 * (n + 960 * i) / rate)).ToArray();
        capture.Process(tone, 1);
        await Task.Delay(1);
    }
    for (int i = 0; i < 70; i++) {
        capture.Process(new float[960], 1);
        await Task.Delay(1);
    }
    var deadline = DateTime.UtcNow.AddSeconds(5);
    while (Volatile.Read(ref notified) == 0 && DateTime.UtcNow < deadline) await Task.Delay(10);
    if (handler.Calls != 1 || notified != 1) throw new Exception("speech did not reach transcription callback");
}
}
}

sealed class MockHandler : HttpMessageHandler {
    public string Mode = "";
    public int Calls;
    public bool FailBoth;
    public HttpStatusCode GeminiStatus = HttpStatusCode.NotFound;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
        Calls++;
        if (Mode == "gemini") {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            string expected = Calls == 1 ? "gemini-transcribe-1:generateContent" : "gemini-3.5-transcribe:generateContent";
            if (!request.RequestUri!.AbsolutePath.EndsWith(expected, StringComparison.Ordinal))
                throw new Exception("incorrect transcription model");
            var part = json.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("inline_data");
            var config = json.RootElement.GetProperty("generationConfig").GetProperty("audioTranscriptionConfig");
            if (config.GetProperty("languageCodes")[0].GetString() != "ja-JP" ||
                !config.GetProperty("customVocabulary").EnumerateArray().Any(v => v.GetString() == "BOT") ||
                !config.GetProperty("customVocabulary").EnumerateArray().Any(v => v.GetString() == "立川君"))
                throw new Exception("transcription hints missing");
            if (part.GetProperty("mime_type").GetString() != "audio/wav" ||
                Convert.FromBase64String(part.GetProperty("data").GetString()!).Length <= 44)
                throw new Exception("invalid Gemini audio request");
            if (Calls == 1 || FailBoth) return new HttpResponseMessage(GeminiStatus) { Content = new StringContent("{}") };
            return new HttpResponseMessage(HttpStatusCode.OK) {
                Content = new StringContent("{\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"テスト\"}]}}]}", Encoding.UTF8, "application/json")
            };
        }
        if (Mode != "openai" || request.RequestUri?.AbsolutePath != "/v1/audio/transcriptions")
            throw new Exception("unexpected request");
        var multipart = request.Content as MultipartFormDataContent ?? throw new Exception("not multipart");
        var parts = multipart.ToArray();
        if (!parts.Any(p => p.Headers.ContentDisposition?.Name?.Trim('"') == "model" &&
                           p.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult() == "gpt-transcribe") ||
            !parts.Any(p => p.Headers.ContentType?.MediaType == "audio/wav"))
            throw new Exception("invalid OpenAI request");
        return new HttpResponseMessage(HttpStatusCode.OK) {
            Content = new StringContent("{\"text\":\"テスト\"}", Encoding.UTF8, "application/json")
        };
    }
}
