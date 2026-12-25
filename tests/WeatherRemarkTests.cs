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
        // 既定の閾値: 不快指数80以上が暑い、55以下が寒い。
        const double hot = 80, cold = 55;
        if (WeatherRemark.Classify(61, 18, 60, hot, cold)?.Kind != "rain")
            throw new Exception("rain code should be rain");
        if (WeatherRemark.Classify(95, 25, 60, hot, cold)?.Kind != "rain")
            throw new Exception("thunderstorm should be rain");
        if (WeatherRemark.Classify(71, 0, 80, hot, cold)?.Kind != "snow")
            throw new Exception("snow code should win over cold");
        if (WeatherRemark.Classify(61, 32, 70, hot, cold)?.Kind != "rain")
            throw new Exception("rain should win over hot");
        // 不快指数の例 (READMEと同じ値): 29℃・湿度70% → 80 で暑い。
        var hotDay = WeatherRemark.Classify(0, 29, 70, hot, cold);
        if (hotDay?.Kind != "hot" || hotDay.DiscomfortIndex != 80)
            throw new Exception("29C/70% (index 80) should be hot");
        if (WeatherRemark.Classify(0, 35, 60, hot, cold)?.Kind != "hot")
            throw new Exception("35C/60% (index 87) should be hot");
        // 同じ気温でも湿度が低ければ暑い判定にならない
        // (30℃・湿度30% → 不快指数約75)。
        if (WeatherRemark.Classify(0, 30, 30, hot, cold) != null)
            throw new Exception("30C/30% (index about 75) should be no remark");
        // 10℃・湿度50% → 52 で寒い。15℃・湿度50% → 59 は肌寒い程度で対象外。
        var coldDay = WeatherRemark.Classify(0, 10, 50, hot, cold);
        if (coldDay?.Kind != "cold" || coldDay.DiscomfortIndex != 52)
            throw new Exception("10C/50% (index 52) should be cold");
        if (WeatherRemark.Classify(0, 15, 50, hot, cold) != null)
            throw new Exception("15C/50% (index 59) should be no remark");
        if (WeatherRemark.Classify(2, 22, 50, hot, cold) != null)
            throw new Exception("22C/50% (index 68, comfortable) should be no remark");
        // 閾値は変えられる (暑い85・寒い50なら29℃/70%も10℃/50%も対象外)。
        if (WeatherRemark.Classify(0, 29, 70, 85, 50) != null)
            throw new Exception("custom hot threshold should apply");
        if (WeatherRemark.Classify(0, 10, 50, 85, 50) != null)
            throw new Exception("custom cold threshold should apply");
        // 湿度が無ければ雨・雪だけ判定する。
        if (WeatherRemark.Classify(61, 18, null, hot, cold)?.Kind != "rain")
            throw new Exception("rain without humidity should be rain");
        if (WeatherRemark.Classify(0, 35, null, hot, cold) != null)
            throw new Exception("hot without humidity should be no remark");
        // 範囲外の数値は外部応答として信用しない。
        if (WeatherRemark.Classify(61, 100000000, 50, hot, cold) != null)
            throw new Exception("absurd temperature should be rejected");
        if (WeatherRemark.Classify(999, 10, 50, hot, cold) != null)
            throw new Exception("absurd weather code should be rejected");
        if (WeatherRemark.Classify(61, double.NaN, 50, hot, cold) != null)
            throw new Exception("NaN temperature should be rejected");
        if (WeatherRemark.Classify(0, 30, 101, hot, cold) != null)
            throw new Exception("humidity over 100 should be rejected");
        if (WeatherRemark.Classify(0, 30, double.NaN, hot, cold) != null)
            throw new Exception("NaN humidity should be rejected");
        // 不快指数の計算式そのもの (READMEの例)。
        if (Math.Round(WeatherRemark.DiscomfortIndex(35, 60)) != 87
                || Math.Round(WeatherRemark.DiscomfortIndex(30, 80)) != 83
                || Math.Round(WeatherRemark.DiscomfortIndex(27, 55)) != 75
                || Math.Round(WeatherRemark.DiscomfortIndex(22, 50)) != 68
                || Math.Round(WeatherRemark.DiscomfortIndex(5, 50)) != 46)
            throw new Exception("discomfort index formula should match the examples");
    }

    static void TestParseResponse() {
        var remark = WeatherRemark.ParseResponse(
            "{\"current\":{\"temperature_2m\":8.4,\"relative_humidity_2m\":80,"
            + "\"weather_code\":63}}", 80, 55);
        if (remark?.Kind != "rain" || remark.TemperatureCelsius != 8.4)
            throw new Exception("valid response should parse");
        var hot = WeatherRemark.ParseResponse(
            "{\"current\":{\"temperature_2m\":29,\"relative_humidity_2m\":70,"
            + "\"weather_code\":0}}", 80, 55);
        if (hot?.Kind != "hot" || hot.DiscomfortIndex != 80)
            throw new Exception("hot response should parse as hot");
        // 湿度が欠けていれば雨だけ判定し、暑い判定はしない。
        if (WeatherRemark.ParseResponse(
                "{\"current\":{\"temperature_2m\":18,\"weather_code\":63}}",
                80, 55)?.Kind != "rain")
            throw new Exception("rain without humidity should parse");
        if (WeatherRemark.ParseResponse(
                "{\"current\":{\"temperature_2m\":35,\"weather_code\":0}}",
                80, 55) != null)
            throw new Exception("hot without humidity should be no remark");
        // 文字列で来た数値は使わない (応答の文字列を指示へ入れない)。
        if (WeatherRemark.ParseResponse(
                "{\"current\":{\"temperature_2m\":\"8\",\"relative_humidity_2m\":80,"
                + "\"weather_code\":63}}", 80, 55) != null)
            throw new Exception("string temperature should be rejected");
        if (WeatherRemark.ParseResponse(
                "{\"current\":{\"temperature_2m\":8,\"relative_humidity_2m\":\"80\","
                + "\"weather_code\":63}}", 80, 55) != null)
            throw new Exception("string humidity should be rejected");
        if (WeatherRemark.ParseResponse(
                "{\"current\":{\"temperature_2m\":8,\"relative_humidity_2m\":80,"
                + "\"weather_code\":\"rain\"}}", 80, 55) != null)
            throw new Exception("string weather code should be rejected");
        if (WeatherRemark.ParseResponse("{\"current\":{}}", 80, 55) != null)
            throw new Exception("missing fields should be rejected");
        if (WeatherRemark.ParseResponse("not json", 80, 55) != null)
            throw new Exception("broken json should be rejected");
        if (WeatherRemark.ParseResponse(
                "{\"current\":{\"temperature_2m\":22,\"relative_humidity_2m\":50,"
                + "\"weather_code\":0}}", 80, 55) != null)
            throw new Exception("comfortable weather should be no remark");
    }

    static void TestSettings() {
        var disabled = WeatherSettings.FromJson(
            "{\"enabled\":false,\"latitude\":35.7,\"longitude\":139.7}");
        if (disabled.IsUsable)
            throw new Exception("enabled false should not be usable");
        var enabled = WeatherSettings.FromJson(
            "{\"enabled\":true,\"latitude\":35.7,\"longitude\":139.7}");
        if (!enabled.IsUsable || enabled.HotDiscomfortIndex != 80
                || enabled.ColdDiscomfortIndex != 55)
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
            + "\"hotDiscomfortIndex\":85,\"coldDiscomfortIndex\":50}");
        if (custom.HotDiscomfortIndex != 85 || custom.ColdDiscomfortIndex != 50)
            throw new Exception("discomfort index thresholds should be configurable");
        // 暑い閾値が寒い閾値以下という矛盾した組み合わせは既定に戻す。
        var contradictory = WeatherSettings.FromJson(
            "{\"enabled\":true,\"latitude\":35.7,\"longitude\":139.7,"
            + "\"hotDiscomfortIndex\":50,\"coldDiscomfortIndex\":60}");
        if (contradictory.HotDiscomfortIndex != 80
                || contradictory.ColdDiscomfortIndex != 55)
            throw new Exception("contradictory thresholds should fall back to defaults");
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
                || instruction.Contains("あったかくしてね")
                || instruction.Contains("水分補給してね"))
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
        string hot = WeatherRemark.Instruction(
            new WeatherRemark.Remark("hot", 32.0, 84));
        if (!hot.Contains("暑い") || !hot.Contains("こっちは暑いよ"))
            throw new Exception("hot instruction should mention the heat");
        if (!hot.Contains("あなたの側の天気")
                || !hot.Contains("相手への注意喚起")
                || hot.Contains("水分補給してね"))
            throw new Exception("hot instruction should stay BOT-side without advice");
    }
}
