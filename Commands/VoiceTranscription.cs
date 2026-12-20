using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using SecondBot.Client;

namespace _2ndbot.Commands {
    internal sealed class VoiceTranscription {
        private readonly GeminiClient? gemini;
        private readonly string? openaiKey;
        private static readonly HttpClient sharedHttp = new HttpClient();
        private readonly HttpClient http;

        public VoiceTranscription(string? geminiKey, string? geminiModel, string? openaiKey, HttpClient? httpClient = null) {
            http = httpClient ?? sharedHttp;
            if (!string.IsNullOrWhiteSpace(geminiKey))
                gemini = new GeminiClient(geminiKey, geminiModel, hideErrorDetails: true, httpClient: http);
            else if (!string.IsNullOrWhiteSpace(openaiKey))
                this.openaiKey = openaiKey;
        }

        public bool Enabled => gemini != null || openaiKey != null;

        public async Task<string> TranscribeAsync(byte[] wav, CancellationToken cancellationToken) {
            string text;
            if (gemini != null) {
                var request = new {
                    contents = new[] {
                        new {
                            parts = new object[] {
                                new { text = "音声中の発話だけを原語で文字起こししてください。話者の識別情報や説明は出力しないでください。発話がなければ空文字にしてください。" },
                                new { inline_data = new { mime_type = "audio/wav", data = Convert.ToBase64String(wav) } }
                            }
                        }
                    }
                };
                string json = JsonSerializer.Serialize(request);
                string response = await gemini.GenerateContentAsync(json, cancellationToken);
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
