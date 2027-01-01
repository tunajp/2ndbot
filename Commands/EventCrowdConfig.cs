using System.Text.Json;
using LibreMetaverse;

namespace SecondBot.Client {
    // イベント混雑検知の全体設定 (汎用化、2027-01-01 つな発案)。
    //
    // BOTフォルダの event-crowd.json で運用者が設定する。
    // greet.json と同じ作法: 再起動なしで読み直し、壊れたJSONでは
    // 即オフに倒す (中途半端な設定で動かさない)。公開版既定は
    // 完全オフで、オーナーが mode を shadow / on にしたときだけ
    // 動く。対象場所は patrol.json の EventSitOnCrowd=true の
    // 場所だけ (場所フラグと全体設定の両方が有効なときだけ)。
    //
    // - mode: off (既定) / shadow (判断とログだけ、行動は
    //   しない。まずこれでデータを取る) / on (実際に静かにする)
    // - sensitivity: loose / normal (既定) / sensitive のプリセット。
    //   数値の直接指定は受け付けない (EventCrowdThresholds)。
    // 検知してもオーナーへIM通知はしない (2027-01-01 つな判断で
    // 通知機能は廃止)。記録はログだけに残し、見守りで確認する。
    enum EventCrowdMode { Off, Shadow, On }

    class EventCrowdConfig {
        public EventCrowdMode Mode = EventCrowdMode.Off;
        public EventCrowdSensitivity Sensitivity = EventCrowdSensitivity.Normal;

        public EventCrowdThresholds Thresholds
            => EventCrowdThresholds.For(this.Sensitivity);

        internal static EventCrowdConfig FromJson(string json) {
            var config = new EventCrowdConfig();
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("event-crowd.json root is not an object");
            foreach (var prop in doc.RootElement.EnumerateObject()) {
                if (prop.Name.StartsWith("_")) continue;
                switch (prop.Name) {
                    case "mode" when prop.Value.ValueKind == JsonValueKind.String:
                        config.Mode = prop.Value.GetString()?.Trim().ToLowerInvariant() switch {
                            "shadow" => EventCrowdMode.Shadow,
                            "on" => EventCrowdMode.On,
                            _ => EventCrowdMode.Off,
                        };
                        break;
                    case "sensitivity" when prop.Value.ValueKind == JsonValueKind.String:
                        config.Sensitivity = prop.Value.GetString()?.Trim().ToLowerInvariant() switch {
                            "loose" => EventCrowdSensitivity.Loose,
                            "sensitive" => EventCrowdSensitivity.Sensitive,
                            _ => EventCrowdSensitivity.Normal,
                        };
                        break;
                }
            }
            return config;
        }
    }

    class EventCrowdConfigStore {
        readonly string path;
        EventCrowdConfig current = new EventCrowdConfig();
        readonly ConfigReloadGate reloadGate = new ConfigReloadGate();

        public EventCrowdConfigStore(string path) { this.path = path; }

        public EventCrowdConfig Current {
            get {
                DateTime currentMtime = DateTime.MinValue;
                long size = -1;
                try {
                    var stat = ConfigReloadGate.Stat(this.path);
                    if (stat == null) {
                        this.current = new EventCrowdConfig();
                        this.reloadGate.Reset();
                        return this.current;
                    }
                    (currentMtime, size) = stat.Value;
                    if (this.reloadGate.ShouldAttempt(currentMtime, size, DateTime.UtcNow)) {
                        this.current = EventCrowdConfig.FromJson(File.ReadAllText(this.path));
                        this.reloadGate.Succeeded(currentMtime, size);
                        var t = this.current.Thresholds;
                        Console.WriteLine("event crowd: config loaded mode=" + this.current.Mode
                            + " sensitivity=" + this.current.Sensitivity
                            + " enter=" + t.EnterCount + "/+" + t.EnterRise
                            + " exit=" + t.ExitCount);
                    }
                } catch (Exception ex) {
                    // 壊れた設定では即オフ (greet と同じ作法)。
                    this.current = new EventCrowdConfig();
                    if (this.reloadGate.Failed(currentMtime, size, DateTime.UtcNow))
                        Console.WriteLine("event crowd: config load failed, disabled: " + ex.GetType().Name);
                }
                return this.current;
            }
        }
    }
}
