using System.Text;
using System.Text.Json;
using SecondBot.Client;

namespace _2ndbot.Commands {
    internal sealed class VoiceGeminiClient {
        private readonly string apiKey;
        private readonly string operation;
        private readonly string[] models;
        private readonly HttpClient http;
        private long calls;

        public VoiceGeminiClient(string apiKey, string operation, string[] models, HttpClient http) {
            this.apiKey = apiKey;
            this.operation = operation;
            this.models = models;
            this.http = http;
        }

        public long Calls => Interlocked.Read(ref calls);

        public async Task<string> SendAsync(Func<string, object> createPayload, CancellationToken token) {
            for (int i = 0; i < models.Length; i++) {
                string model = models[i];
                string url = operation == "transcription"
                    ? "https://generativelanguage.googleapis.com/v1beta/models/" + model + ":generateContent"
                    : "https://generativelanguage.googleapis.com/v1beta/decisions";
                using var request = new HttpRequestMessage(HttpMethod.Post, url);
                request.Headers.Add("x-goog-api-key", apiKey);
                request.Content = new StringContent(JsonSerializer.Serialize(createPayload(model)), Encoding.UTF8, "application/json");
                long count = Interlocked.Increment(ref calls);
                Console.WriteLine("voice: " + operation + " request model=" + model + " api_calls=" + count);
                using var response = await http.SendAsync(request, token);
                if (response.IsSuccessStatusCode) {
                    Console.WriteLine("voice: " + operation + " success model=" + model + " fallback=" + (i > 0));
                    return await response.Content.ReadAsStringAsync(token);
                }
                Console.WriteLine("voice: " + operation + " HTTP " + (int)response.StatusCode + " model=" + model);
                if (i + 1 < models.Length && GeminiClient.IsFallbackStatus((int)response.StatusCode)) {
                    Console.WriteLine("voice: " + operation + " fallback " + model + " -> " + models[i + 1]);
                    continue;
                }
                throw new HttpRequestException("Voice " + operation + " request failed.", null, response.StatusCode);
            }
            throw new InvalidOperationException("No voice Gemini model configured.");
        }
    }
}
