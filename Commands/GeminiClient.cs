namespace SecondBot.Client {
    // Geminiモデルの試行順とフォールバックを共通化する。
    // 404(使えない)・429(枠切れ)・503(混雑)のときだけ次のモデルへ進む。
    // 成功したモデルはその日(JST)のうち先頭に置き、翌日は先頭から試し直す。
    public class GeminiClient {
        private static readonly string[] DefaultChain = {
            "gemini-3.5-flash-lite",
            "gemini-3.1-flash-lite",
            "gemini-flash-lite-latest",
        };

        private readonly string? apiKey;
        private readonly string? configuredModel;
        private readonly bool hideErrorDetails;
        private readonly HttpClient httpClient;
        private static readonly HttpClient sharedHttpClient = new HttpClient();
        private string? preferredModel;
        private DateTime preferredDateJst = DateTime.MinValue;
        private readonly object sync = new object();

        public GeminiClient(string? apiKey, string? configuredModel, bool hideErrorDetails = false, HttpClient? httpClient = null) {
            this.apiKey = apiKey;
            this.configuredModel = configuredModel;
            this.hideErrorDetails = hideErrorDetails;
            this.httpClient = httpClient ?? sharedHttpClient;
        }

        public static bool IsFallbackStatus(int statusCode) {
            return statusCode == 404 || statusCode == 429 || statusCode == 503;
        }

        public List<string> BuildChain() {
            var chain = new List<string>();
            void Add(string? model) {
                if (!string.IsNullOrEmpty(model) && !chain.Contains(model)) chain.Add(model);
            }
            lock (this.sync) {
                if (this.preferredModel != null
                    && this.preferredDateJst.Date == DateTime.UtcNow.AddHours(9).Date) {
                    Add(this.preferredModel);
                }
            }
            Add(this.configuredModel);
            foreach (string model in DefaultChain) Add(model);
            return chain;
        }

        // 成功した応答本文を返す。全モデル失敗時は例外。
        public async Task<string> GenerateContentAsync(string json, CancellationToken cancellationToken = default) {
            var chain = BuildChain();
            string lastError = "";
            {
                for (int i = 0; i < chain.Count; i++) {
                    string model = chain[i];
                    using var request = new HttpRequestMessage(HttpMethod.Post,
                        "https://generativelanguage.googleapis.com/v1beta/models/" + model + ":generateContent");
                    request.Headers.Add("x-goog-api-key", this.apiKey);
                    request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
                    if (this.hideErrorDetails)
                        Console.WriteLine("voice: reply request model=" + model + " api_attempt=" + (i + 1));
                    using var response = await this.httpClient.SendAsync(request, cancellationToken);
                    string responseText = await response.Content.ReadAsStringAsync(cancellationToken);
                    if (response.IsSuccessStatusCode) {
                        lock (this.sync) {
                            this.preferredModel = model;
                            this.preferredDateJst = DateTime.UtcNow.AddHours(9);
                        }
                        string version = "";
                        try {
                            using (var document = System.Text.Json.JsonDocument.Parse(responseText)) {
                                if (document.RootElement.TryGetProperty("modelVersion", out var v)) {
                                    version = v.GetString() ?? "";
                                }
                            }
                        } catch { }
                        Console.WriteLine("Gemini model: " + model
                            + (version.Length > 0 ? " (modelVersion: " + version + ")" : ""));
                        return responseText;
                    }
                    lastError = "Gemini API error " + (int)response.StatusCode
                        + " on " + model + (this.hideErrorDetails ? "" : ": " + responseText);
                    Console.WriteLine(lastError);
                    if (!IsFallbackStatus((int)response.StatusCode)) break;
                    if (i + 1 < chain.Count) {
                        Console.WriteLine("Gemini fallback: " + model + " -> " + chain[i + 1]);
                    }
                }
            }
            throw new Exception(lastError.Length > 0 ? lastError : "Gemini API error");
        }
    }
}
