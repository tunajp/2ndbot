using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace _2ndbot.Commands {
    internal sealed class VoiceTranscription {
        private readonly VoiceGeminiClient? gemini;
        private readonly string? openaiKey;
        private readonly string[] vocabulary;
        private long openaiCalls;
        private static readonly HttpClient sharedHttp = new HttpClient();
        private readonly HttpClient http;

        public VoiceTranscription(string? geminiKey, string? geminiModel, string? openaiKey, HttpClient? httpClient = null,
            IEnumerable<string>? vocabulary = null) {
            http = httpClient ?? sharedHttp;
            this.vocabulary = (vocabulary ?? Array.Empty<string>()).Append("立川君")
                .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.Ordinal).Take(1000).ToArray();
            if (!string.IsNullOrWhiteSpace(geminiKey))
                gemini = new VoiceGeminiClient(geminiKey, "transcription",
                    new[] { "gemini-transcribe-1", "gemini-3.5-transcribe" }, http);
            else if (!string.IsNullOrWhiteSpace(openaiKey))
                this.openaiKey = openaiKey;
        }

        public bool Enabled => gemini != null || openaiKey != null;
        public long ApiCalls => gemini?.Calls ?? Interlocked.Read(ref openaiCalls);

        public async Task<string> TranscribeAsync(byte[] wav, CancellationToken cancellationToken) {
            string text;
            if (gemini != null) {
                var request = new {
                    contents = new[] {
                        new {
                            parts = new object[] {
                                new { inline_data = new { mime_type = "audio/wav", data = Convert.ToBase64String(wav) } }
                            }
                        }
                    },
                    generationConfig = new { audioTranscriptionConfig = new { languageCodes = new[] { "ja-JP" }, customVocabulary = vocabulary } }
                };
                string response = await gemini.SendAsync(_ => request, cancellationToken);
                using var document = JsonDocument.Parse(response);
                var candidates = document.RootElement.GetProperty("candidates");
                if (candidates.GetArrayLength() == 0)
                    throw new InvalidOperationException("Gemini returned no transcription candidate.");
                var parts = candidates[0].GetProperty("content").GetProperty("parts");
                text = string.Concat(parts.EnumerateArray()
                    .Where(part => part.TryGetProperty("text", out _))
                    .Select(part => part.GetProperty("text").GetString()));
            } else if (openaiKey != null) {
                using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/audio/transcriptions");
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", openaiKey);
                using var content = new MultipartFormDataContent();
                content.Add(new StringContent("gpt-transcribe"), "model");
                var audio = new ByteArrayContent(wav);
                audio.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
                content.Add(audio, "file", "voice.wav");
                request.Content = content;
                long count = Interlocked.Increment(ref openaiCalls);
                Console.WriteLine("voice: transcription request model=gpt-transcribe api_calls=" + count);
                using var response = await http.SendAsync(request, cancellationToken);
                if (!response.IsSuccessStatusCode)
                    throw new HttpRequestException("OpenAI transcription failed.", null, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
                text = json.RootElement.GetProperty("text").GetString() ?? "";
            } else {
                throw new InvalidOperationException("Voice transcription is not configured.");
            }
            return Regex.Replace(text.Trim(), @"\b[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}\b", "[UUID]");
        }
    }
}
