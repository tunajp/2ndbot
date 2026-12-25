using System.Globalization;
using System.Text.Json;

namespace SecondBot.Client {

    // 雨の日・暑い日・寒い日の一言 (issue #151)。
    // BOTフォルダの weather.json で有効化と場所 (緯度・経度) を設定すると、
    // Open-Meteo (キー不要) の現在の天気を見て、雨・雪・暑い・寒いときだけ
    // 返答に天気の一言を添えるようシステム指示へ固定文を足す。
    // 暑い・寒いは気温だけでなく湿度も入れた不快指数で判定する
    // (既定は暑い80以上・寒い55以下。日本人の体感の目安で、
    // weather.json で地域に合わせて変えられる)。
    //
    // - 既定は無効。ファイルが無い／enabled が false なら取得もしない。
    // - 取得は裏で非同期に行い、返答はキャッシュだけを見る (待たせない)。
    //   更新は1時間に1回まで、失敗時も次の試行まで間隔を空ける。
    //   キャッシュが3時間より古い場合は使わない (古い天気で喋らない)。
    // - 外部APIの応答からは天気コード (整数)・気温・湿度 (数値) だけを
    //   範囲検証して使い、応答の文字列は指示へ引用しない。
    //   応答サイズには上限を付け、タイムアウトも付ける。
    // - 座標はログにも指示にも出さない。場所の名前も言わせない
    //   (天気の言及から大まかな場所は推論され得るので、サンプルでは
    //   座標を小数1桁程度に粗くするよう案内する)。
    // - 天気はBOT側のものとして言わせる (「こっちは雨だよ」等)。
    //   相手の現地の天気であるかのような言い方や、相手への注意喚起
    //   (傘・水分補給・服装の心配など) はさせない。相手が別の場所に
    //   いればそちらは雨・暑さ・寒さとは限らないため。
    // - 同じ相手には1日1回まで (日本時間の日付で判定、ボイスは全体で1回)。
    //   記録はプロセス内メモリのみで、再起動するとその日もう1回出る
    //   ことがある (季節の挨拶と同じ扱い)。
    public class WeatherSettings {
        public bool Enabled { get; private set; }
        public double? Latitude { get; private set; }
        public double? Longitude { get; private set; }
        // 不快指数 (気温と湿度から計算) の閾値。
        // この値以上なら「暑い」、この値以下なら「寒い」とみなす。
        // 既定80/55は日本人の体感の目安 (READMEに体感の表と例がある)。
        public double HotDiscomfortIndex { get; private set; } = 80.0;
        public double ColdDiscomfortIndex { get; private set; } = 55.0;

        public bool IsUsable => this.Enabled
            && this.Latitude is double lat && lat >= -90 && lat <= 90
            && this.Longitude is double lon && lon >= -180 && lon <= 180;

        public static WeatherSettings FromJson(string json) {
            var settings = new WeatherSettings();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return settings;
            if (root.TryGetProperty("enabled", out var enabled)
                    && enabled.ValueKind is JsonValueKind.True or JsonValueKind.False) {
                settings.Enabled = enabled.GetBoolean();
            }
            settings.Latitude = ReadNumber(root, "latitude", -90, 90);
            settings.Longitude = ReadNumber(root, "longitude", -180, 180);
            double? hot = ReadNumber(root, "hotDiscomfortIndex", 40, 120);
            if (hot != null) settings.HotDiscomfortIndex = hot.Value;
            double? cold = ReadNumber(root, "coldDiscomfortIndex", 0, 100);
            if (cold != null) settings.ColdDiscomfortIndex = cold.Value;
            // 暑い閾値が寒い閾値以下だと判定が矛盾するので、
            // その組み合わせは既定に戻す (片方だけの書き間違い対策)。
            if (settings.HotDiscomfortIndex <= settings.ColdDiscomfortIndex) {
                settings.HotDiscomfortIndex = 80.0;
                settings.ColdDiscomfortIndex = 55.0;
            }
            return settings;
        }

        // 数値で、有限で、範囲内のものだけ読む。それ以外は null
        // (文字列で書かれた座標などを黙って受け付けない)。
        private static double? ReadNumber(JsonElement root, string name,
                double min, double max) {
            if (!root.TryGetProperty(name, out var value)
                    || value.ValueKind != JsonValueKind.Number
                    || !value.TryGetDouble(out double number)
                    || !double.IsFinite(number)
                    || number < min || number > max) return null;
            return number;
        }
    }

    // weather.json の読み込み (mtime で再読み込み)。
    // 無ければ無効、壊れていたら前の設定を保持する
    // (初回から壊れている場合は無効のまま)。無効化したいときは
    // ファイルを壊すのではなく enabled: false と書くこと。
    public class WeatherSettingsStore {
        private readonly string path;
        private DateTime loadedAt = DateTime.MinValue;
        private WeatherSettings current = new WeatherSettings();

        public WeatherSettingsStore(string path) { this.path = path; }

        public WeatherSettings Current {
            get {
                try {
                    if (File.Exists(this.path)) {
                        var mtime = File.GetLastWriteTimeUtc(this.path);
                        if (mtime > this.loadedAt) {
                            this.current = WeatherSettings.FromJson(
                                File.ReadAllText(this.path));
                            this.loadedAt = mtime;
                            Console.WriteLine("weather: config loaded from "
                                + Path.GetFileName(this.path)
                                + " enabled=" + this.current.IsUsable);
                        }
                    }
                } catch (Exception e) {
                    Console.WriteLine("weather.json: " + e.Message);
                }
                return this.current;
            }
        }
    }

    public class WeatherRemark {
        public class Remark {
            public string Kind { get; } // rain / snow / hot / cold
            public double TemperatureCelsius { get; }
            // 湿度が取れたときの不快指数 (四捨五入済み)。診断ログ用。
            public double? DiscomfortIndex { get; }
            public Remark(string kind, double temperatureCelsius,
                    double? discomfortIndex = null) {
                this.Kind = kind;
                this.TemperatureCelsius = temperatureCelsius;
                this.DiscomfortIndex = discomfortIndex;
            }
        }

        // WMO 天気コードのうち雨・雪にあたるもの (Open-Meteo の weather_code)。
        private static readonly HashSet<int> RainCodes = new() {
            51, 53, 55, 56, 57, 61, 63, 65, 66, 67, 80, 81, 82, 95, 96, 99 };
        private static readonly HashSet<int> SnowCodes = new() {
            71, 73, 75, 77, 85, 86 };

        public static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(1);
        public static readonly TimeSpan CacheMaxAge = TimeSpan.FromHours(3);
        private const int MaxResponseBytes = 64 * 1024;

        // HttpClient は使い回す (毎回作るとソケット枯渇の元になる)。
        private static readonly HttpClient Http = new HttpClient {
            Timeout = TimeSpan.FromSeconds(10),
        };

        private readonly WeatherSettingsStore settingsStore;
        private readonly object gate = new object();
        private Remark? cached;
        private DateTime cachedAtUtc = DateTime.MinValue;
        private DateTime lastAttemptUtc = DateTime.MinValue;
        private bool fetching;
        private readonly HashSet<string> remarked = new HashSet<string>();
        private string remarkedDate = "";

        public WeatherRemark(WeatherSettingsStore settingsStore) {
            this.settingsStore = settingsStore;
        }

        // テスト用: 取得済みの天気を直接入れる。
        // テストで実ネットワークへ出ないよう、更新試行は済んだ扱いにする。
        internal void SetCacheForTest(Remark? remark, DateTime atUtc) {
            lock (this.gate) {
                this.cached = remark;
                this.cachedAtUtc = atUtc;
                this.lastAttemptUtc = DateTime.MaxValue;
            }
        }

        // 不快指数 (temperature-humidity index)。
        // 気温 (℃) と相対湿度 (%) から蒸し暑さ・肌寒さの体感を表す。
        // 例: 29℃・湿度70% → 約80 (半数以上が不快に感じるあたり)、
        // 10℃・湿度50% → 約52 (寒い)。体感の表と例はREADME参照。
        public static double DiscomfortIndex(double temperatureCelsius,
                double humidityPercent) {
            return 0.81 * temperatureCelsius
                + 0.01 * humidityPercent * (0.99 * temperatureCelsius - 14.3)
                + 46.3;
        }

        // 天気コード・気温・湿度から一言の種類を決める。対象でなければ null。
        // 雨・雪を暑さ・寒さより優先する (雪の日は雪の話をする)。
        // 暑い・寒いは四捨五入した不快指数で判定する
        // (READMEの例の値と判定がずれないように)。
        // 湿度が無い (null) 場合は雨・雪だけ判定する。
        public static Remark? Classify(int weatherCode, double temperatureCelsius,
                double? humidityPercent,
                double hotDiscomfortIndex, double coldDiscomfortIndex) {
            if (weatherCode < 0 || weatherCode > 99
                    || !double.IsFinite(temperatureCelsius)
                    || temperatureCelsius < -60 || temperatureCelsius > 60) return null;
            double? index = null;
            if (humidityPercent is double humidity) {
                if (!double.IsFinite(humidity) || humidity < 0 || humidity > 100)
                    return null;
                index = Math.Round(DiscomfortIndex(temperatureCelsius, humidity));
            }
            if (SnowCodes.Contains(weatherCode))
                return new Remark("snow", temperatureCelsius, index);
            if (RainCodes.Contains(weatherCode))
                return new Remark("rain", temperatureCelsius, index);
            if (index is double value) {
                if (value >= hotDiscomfortIndex)
                    return new Remark("hot", temperatureCelsius, index);
                if (value <= coldDiscomfortIndex)
                    return new Remark("cold", temperatureCelsius, index);
            }
            return null;
        }

        // Open-Meteo の応答JSONから current の天気コード・気温・湿度だけを読む。
        // 数値以外・範囲外の場合は null (文字列は一切使わない)。
        // 湿度だけ欠けている場合は雨・雪の判定だけ行う。
        public static Remark? ParseResponse(string json,
                double hotDiscomfortIndex, double coldDiscomfortIndex) {
            try {
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("current", out var current)
                        || current.ValueKind != JsonValueKind.Object) return null;
                if (!current.TryGetProperty("weather_code", out var code)
                        || code.ValueKind != JsonValueKind.Number
                        || !code.TryGetInt32(out int weatherCode)) return null;
                if (!current.TryGetProperty("temperature_2m", out var temp)
                        || temp.ValueKind != JsonValueKind.Number
                        || !temp.TryGetDouble(out double temperature)) return null;
                double? humidity = null;
                if (current.TryGetProperty("relative_humidity_2m", out var hum)) {
                    if (hum.ValueKind != JsonValueKind.Number
                            || !hum.TryGetDouble(out double value)) return null;
                    humidity = value;
                }
                return Classify(weatherCode, temperature, humidity,
                    hotDiscomfortIndex, coldDiscomfortIndex);
            } catch (JsonException) {
                return null;
            }
        }

        internal static string BuildUrl(double latitude, double longitude) {
            return "https://api.open-meteo.com/v1/forecast?latitude="
                + latitude.ToString("0.####", CultureInfo.InvariantCulture)
                + "&longitude="
                + longitude.ToString("0.####", CultureInfo.InvariantCulture)
                + "&current=temperature_2m,relative_humidity_2m,weather_code";
        }

        // 今の返答に天気の一言の指示を足してよいか。
        // 足してよい場合は「この相手には今日言った」として記録し、
        // 一言の種類と気温を返す。足さない場合は null。
        // キャッシュが古ければ裏で更新を始めるが、返答は待たない。
        public Remark? TryInstruction(DateTime utcNow, string personKey) {
            var settings = this.settingsStore.Current;
            if (!settings.IsUsable) return null;
            this.MaybeRefresh(utcNow, settings);
            Remark? remark;
            lock (this.gate) {
                if (this.cached == null || utcNow - this.cachedAtUtc > CacheMaxAge) return null;
                string today = utcNow.AddHours(9).ToString("yyyy-MM-dd");
                if (this.remarkedDate != today) {
                    this.remarked.Clear();
                    this.remarkedDate = today;
                }
                if (!this.remarked.Add(personKey)) return null;
                remark = this.cached;
            }
            return remark;
        }

        private void MaybeRefresh(DateTime utcNow, WeatherSettings settings) {
            lock (this.gate) {
                if (this.fetching || utcNow - this.lastAttemptUtc < RefreshInterval) return;
                this.fetching = true;
                this.lastAttemptUtc = utcNow;
            }
            double latitude = settings.Latitude!.Value;
            double longitude = settings.Longitude!.Value;
            double hotIndex = settings.HotDiscomfortIndex;
            double coldIndex = settings.ColdDiscomfortIndex;
            _ = Task.Run(async () => {
                try {
                    using var response = await Http.GetAsync(
                        BuildUrl(latitude, longitude),
                        HttpCompletionOption.ResponseHeadersRead);
                    if (!response.IsSuccessStatusCode) {
                        Console.WriteLine("weather: fetch failed status="
                            + (int)response.StatusCode);
                        return;
                    }
                    // 巨大な応答でメモリを食わないよう上限までだけ読む。
                    using var stream = await response.Content.ReadAsStreamAsync();
                    var buffer = new byte[MaxResponseBytes + 1];
                    int total = 0;
                    int read;
                    while (total < buffer.Length
                            && (read = await stream.ReadAsync(
                                buffer, total, buffer.Length - total)) > 0) {
                        total += read;
                    }
                    if (total > MaxResponseBytes) {
                        Console.WriteLine("weather: fetch failed reason=response-too-large");
                        return;
                    }
                    string json = System.Text.Encoding.UTF8.GetString(buffer, 0, total);
                    var remark = ParseResponse(json, hotIndex, coldIndex);
                    lock (this.gate) {
                        this.cached = remark;
                        this.cachedAtUtc = DateTime.UtcNow;
                    }
                    Console.WriteLine("weather: fetch ok kind="
                        + (remark?.Kind ?? "none")
                        + (remark != null
                            ? " temp=" + remark.TemperatureCelsius.ToString(
                                "0.0", CultureInfo.InvariantCulture)
                            : "")
                        + (remark?.DiscomfortIndex is double thi
                            ? " thi=" + thi.ToString(
                                "0", CultureInfo.InvariantCulture)
                            : ""));
                } catch (Exception e) {
                    // 例外メッセージにURL (座標入り) が混ざることがあるので出さない。
                    Console.WriteLine("weather: fetch failed reason=" + e.GetType().Name);
                } finally {
                    lock (this.gate) this.fetching = false;
                }
            });
        }

        // 天気の一言を添えるための固定のシステム指示。
        // 場所の名前や座標は含めず、BOT側の天気として言わせる。
        // 相手の現地の天気であるかのような言い方や、相手への
        // 注意喚起はさせない。
        public static string Instruction(Remark remark) {
            string situation = remark.Kind switch {
                "rain" => "あなたのいるあたりでは今、雨が降っています",
                "snow" => "あなたのいるあたりでは今、雪が降っています",
                "hot" => "あなたのいるあたりは今、蒸し暑いです",
                _ => "あなたのいるあたりは今、寒いです",
            };
            string example = remark.Kind switch {
                "rain" => "「こっちは雨だよ」",
                "snow" => "「こっちは雪だよ」",
                "hot" => "「こっちは暑いよ」",
                _ => "「こっちは寒いよ」",
            };
            string temp = Math.Round(remark.TemperatureCelsius)
                .ToString("0", CultureInfo.InvariantCulture);
            return "\n" + situation + "（気温は約" + temp + "℃）。"
                + "これはあなたの側の天気です。"
                + "挨拶や雑談の流れなら、返答のどこかで自分の側の天気として"
                + "触れた短い一言を、相手の言語で自然に1回だけ添えてください"
                + "（例:" + example + "）。"
                + "相手の住む場所の天気であるかのように言ったり、"
                + "傘・水分補給・服装の心配のような相手への注意喚起にしたりしないでください。"
                + "場所の名前も言わないでください。"
                + "既にこの会話で言っていたり、話題が合わなかったりするときは"
                + "無理に入れず、聞かれたことへの答えや重要な内容を省略しないでください。";
        }
    }
}
