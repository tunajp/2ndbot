using SecondBot.Client;

internal static class WeatherRemarkTests {
    public static void Run() {
        TestClassify();
        TestParseResponse();
        TestSettings();
        TestOncePerPersonPerDay();
        TestInstructionDoesNotForce();
    }

    static void TestClassify() {
        if (WeatherRemark.Classify(61, 18, 5)?.Kind != "rain")
            throw new Exception("rain code should be rain");
        if (WeatherRemark.Classify(95, 25, 5)?.Kind != "rain")
            throw new Exception("thunderstorm should be rain");
        if (WeatherRemark.Classify(71, 0, 5)?.Kind != "snow")
            throw new Exception("snow code should win over cold");
        if (WeatherRemark.Classify(0, 5, 5)?.Kind != "cold")
            throw new Exception("temperature at the threshold should be cold");
        if (WeatherRemark.Classify(0, 5.1, 5) != null)
            throw new Exception("clear and not cold should be no remark");
        if (WeatherRemark.Classify(2, 20, 5) != null)
            throw new Exception("cloudy and warm should be no remark");
        // 範囲外の数値は外部応答として信用しない。
        if (WeatherRemark.Classify(61, 100000000, 5) != null)
            throw new Exception("absurd temperature should be rejected");
        if (WeatherRemark.Classify(999, 10, 5) != null)
            throw new Exception("absurd weather code should be rejected");
        if (WeatherRemark.Classify(61, double.NaN, 5) != null)
            throw new Exception("NaN temperature should be rejected");
    }

    static void TestParseResponse() {
        var remark = WeatherRemark.ParseResponse(
            "{\"current\":{\"temperature_2m\":8.4,\"weather_code\":63}}", 5);
        if (remark?.Kind != "rain" || remark.TemperatureCelsius != 8.4)
            throw new Exception("valid response should parse");
        // 文字列で来た数値は使わない (応答の文字列を指示へ入れない)。
        if (WeatherRemark.ParseResponse(
                "{\"current\":{\"temperature_2m\":\"8\",\"weather_code\":63}}", 5) != null)
            throw new Exception("string temperature should be rejected");
        if (WeatherRemark.ParseResponse(
                "{\"current\":{\"temperature_2m\":8,\"weather_code\":\"rain\"}}", 5) != null)
            throw new Exception("string weather code should be rejected");
        if (WeatherRemark.ParseResponse("{\"current\":{}}", 5) != null)
            throw new Exception("missing fields should be rejected");
        if (WeatherRemark.ParseResponse("not json", 5) != null)
            throw new Exception("broken json should be rejected");
        if (WeatherRemark.ParseResponse(
                "{\"current\":{\"temperature_2m\":20,\"weather_code\":0}}", 5) != null)
            throw new Exception("fine weather should be no remark");
    }

    static void TestSettings() {
        var disabled = WeatherSettings.FromJson(
            "{\"enabled\":false,\"latitude\":35.7,\"longitude\":139.7}");
        if (disabled.IsUsable)
            throw new Exception("enabled false should not be usable");
        var enabled = WeatherSettings.FromJson(
            "{\"enabled\":true,\"latitude\":35.7,\"longitude\":139.7}");
        if (!enabled.IsUsable || enabled.ColdBelowCelsius != 5)
            throw new Exception("enabled with coordinates should be usable");
        var outOfRange = WeatherSettings.FromJson(
            "{\"enabled\":true,\"latitude\":999,\"longitude\":139.7}");
        if (outOfRange.IsUsable)
            throw new Exception("out-of-range latitude should not be usable");
        var stringCoords = WeatherSettings.FromJson(
            "{\"enabled\":true,\"latitude\":\"35.7\",\"longitude\":139.7}");
        if (stringCoords.IsUsable)
            throw new Exception("string latitude should not be usable");
        var custom = WeatherSettings.FromJson(
            "{\"enabled\":true,\"latitude\":35.7,\"longitude\":139.7,"
            + "\"coldBelowCelsius\":10}");
        if (custom.ColdBelowCelsius != 10)
            throw new Exception("coldBelowCelsius should be configurable");
        if (new WeatherSettings().IsUsable)
            throw new Exception("default settings should be disabled");
    }

    static void TestOncePerPersonPerDay() {
        string dir = Path.Combine(Path.GetTempPath(),
            "weather-remark-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            string path = Path.Combine(dir, "weather.json");
            File.WriteAllText(path,
                "{\"enabled\":true,\"latitude\":35.7,\"longitude\":139.7}");
            var weather = new WeatherRemark(new WeatherSettingsStore(path));
            var noonUtc = new DateTime(2026, 12, 25, 3, 0, 0, DateTimeKind.Utc);
            weather.SetCacheForTest(new WeatherRemark.Remark("rain", 8.4), noonUtc);
            if (weather.TryInstruction(noonUtc, "person-a")?.Kind != "rain")
                throw new Exception("first reply of the day should get the remark");
            if (weather.TryInstruction(noonUtc.AddHours(1), "person-a") != null)
                throw new Exception("same person should not get it twice a day");
            if (weather.TryInstruction(noonUtc.AddHours(1), "person-b")?.Kind != "rain")
                throw new Exception("a different person should still get it");
            // 日本時間の日付が変わればまた出せる (UTC 15:00 = 翌日0:00 JST)。
            var nextDayUtc = new DateTime(2026, 12, 25, 15, 30, 0, DateTimeKind.Utc);
            weather.SetCacheForTest(new WeatherRemark.Remark("cold", 2.0), nextDayUtc);
            if (weather.TryInstruction(nextDayUtc, "person-a")?.Kind != "cold")
                throw new Exception("next JST day should remark again");
            // 古すぎるキャッシュでは喋らない。
            var stale = new WeatherRemark(new WeatherSettingsStore(path));
            stale.SetCacheForTest(new WeatherRemark.Remark("rain", 8.4),
                noonUtc.AddHours(-4));
            if (stale.TryInstruction(noonUtc, "person-a") != null)
                throw new Exception("stale cache should not remark");
            // 無効ならキャッシュがあっても出さない。
            File.WriteAllText(path,
                "{\"enabled\":false,\"latitude\":35.7,\"longitude\":139.7}");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
            var disabled = new WeatherRemark(new WeatherSettingsStore(path));
            disabled.SetCacheForTest(new WeatherRemark.Remark("rain", 8.4), noonUtc);
            if (disabled.TryInstruction(noonUtc, "person-a") != null)
                throw new Exception("disabled settings should not remark");
        } finally {
            Directory.Delete(dir, recursive: true);
        }
    }

    static void TestInstructionDoesNotForce() {
        string instruction = WeatherRemark.Instruction(
            new WeatherRemark.Remark("rain", 8.4));
        if (!instruction.Contains("雨"))
            throw new Exception("instruction should mention rain");
        if (!instruction.Contains("相手の言語"))
            throw new Exception("instruction should use the other person's language");
        // 天気はBOT側のものとして言わせ、相手の現地の天気であるかの
        // ような言い方や相手への注意喚起はさせない。
        if (!instruction.Contains("あなたの側の天気"))
            throw new Exception("instruction should frame it as the BOT's weather");
        if (!instruction.Contains("こっちは雨だよ"))
            throw new Exception("instruction should give a BOT-side example");
        if (!instruction.Contains("相手への注意喚起"))
            throw new Exception("instruction should forbid advising the other person");
        if (instruction.Contains("傘忘れないでね")
                || instruction.Contains("あったかくしてね"))
            throw new Exception("instruction should not suggest advice phrasing");
        if (!instruction.Contains("無理に入れず"))
            throw new Exception("instruction should not force the remark");
        if (!instruction.Contains("省略しない"))
            throw new Exception("instruction should forbid omitting the answer");
        string cold = WeatherRemark.Instruction(
            new WeatherRemark.Remark("cold", 2.0));
        if (!cold.Contains("寒い") || !cold.Contains("こっちは寒いよ"))
            throw new Exception("cold instruction should mention the cold");
        string snow = WeatherRemark.Instruction(
            new WeatherRemark.Remark("snow", -1.0));
        if (!snow.Contains("こっちは雪だよ"))
            throw new Exception("snow instruction should give a BOT-side example");
    }
}
