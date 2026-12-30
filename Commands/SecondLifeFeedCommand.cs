using System.Xml;
using System.Xml.Linq;

namespace SecondBot.Client {
    static public class SecondLifeFeedCommand {
        // 受信上限。これを超えたら読むのを止める (issue #200)。
        internal const int MaxBytes = 256 * 1024;
        // 失敗時の固定文。例外メッセージや生レスポンスは出さない。
        internal const string FailureMessage =
            "SecondLifeの状態を取得できませんでした。\n";

        public static async Task<String> feed() {
            try {
                using (var client = new HttpClient()) {
                    client.Timeout = TimeSpan.FromSeconds(15);
                    var URL = "https://api.secondlife.com/datafeeds/secondlife.xml";
                    using var response = await client.GetAsync(URL,
                        HttpCompletionOption.ResponseHeadersRead);
                    if (!response.IsSuccessStatusCode) {
                        Console.WriteLine("secondlife feed: HTTP "
                            + (int)response.StatusCode + " "
                            + new Uri(URL).Host);
                        return FailureMessage;
                    }
                    using var stream = await response.Content.ReadAsStreamAsync();
                    using var memory = new MemoryStream();
                    byte[] buffer = new byte[8192];
                    int read;
                    while ((read = await stream.ReadAsync(buffer, 0, buffer.Length)) > 0) {
                        if (memory.Length + read > MaxBytes) {
                            Console.WriteLine("secondlife feed: too large: "
                                + new Uri(URL).Host);
                            return FailureMessage;
                        }
                        memory.Write(buffer, 0, read);
                    }
                    string body = System.Text.Encoding.UTF8.GetString(memory.ToArray());
                    var settings = new XmlReaderSettings {
                        DtdProcessing = DtdProcessing.Prohibit,
                        XmlResolver = null,
                    };
                    using var reader = XmlReader.Create(new StringReader(body), settings);
                    XDocument document = XDocument.Load(reader);
                    XElement? xml = document.Root;
                    string status = xml?.Element("status")?.Value ?? "";
                    string signups = xml?.Element("signups")?.Value ?? "";
                    string inworld = xml?.Element("inworld")?.Value ?? "";
                    if (status.Length == 0 && signups.Length == 0
                            && inworld.Length == 0)
                        return FailureMessage;
                    return "SecondLifeについて、サーバーは" + status + "、"
                        + "アカウント作成数は" + signups + "、"
                        + "現在ログイン中の廃人は" + inworld + "人います。\n";
                }
            } catch (Exception e) {
                Console.WriteLine("secondlife feed failed: " + e.GetType().Name);
                return FailureMessage;
            }
        }
    }
}
