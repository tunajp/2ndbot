using LibreMetaverse.Messages.Linden;
using LibreMetaverse.StructuredData;
using SecondBot.Client;

internal static class EnvironmentDiagnosticsTests {
    public static void Run() {
        TestSummarizeDayCycle();
        TestSummarizeNullAndDefault();
        TestSafeName();
        TestStringsNotLeaked();
    }

    static OSDMap SampleDayCycle() {
        var frame = new OSDMap {
            ["name"] = OSD.FromString("Midday"),
            ["cloud_coverage"] = OSD.FromReal(0.35),
            ["sun_angle"] = OSD.FromReal(1.2),
            ["ambient"] = OSD.FromString("secret-ish-value"),
        };
        var ground = new OSDArray { frame, frame.Copy() };
        var water = new OSDArray { new OSDMap { ["name"] = OSD.FromString("Water") } };
        return new OSDMap {
            ["name"] = OSD.FromString("Default Day Cycle"),
            ["tracks"] = new OSDArray { water, ground, new OSDArray(), new OSDArray(), new OSDArray() },
        };
    }

    static void TestSummarizeDayCycle() {
        string summary = EnvironmentDiagnostics.SummarizeOsd(SampleDayCycle());
        if (!summary.Contains("tracks=5")) throw new Exception("tracks count: " + summary);
        if (!summary.Contains("frames=[1,2,0,0,0]")) throw new Exception("frames: " + summary);
        if (!summary.Contains("cloud_coverage=0.35")) throw new Exception("cloud value: " + summary);
        if (!summary.Contains("sun_angle=1.2")) throw new Exception("sun value: " + summary);
        if (!summary.Contains("name=Default_Day_Cycle")) throw new Exception("name: " + summary);
    }

    static void TestSummarizeNullAndDefault() {
        if (EnvironmentDiagnostics.SummarizeOsd(null) != "null")
            throw new Exception("null osd");
        string nullMessage = EnvironmentDiagnostics.Summarize("region", "Susukino", null);
        if (!nullMessage.Contains("result=null")) throw new Exception(nullMessage);
        var message = new ExtEnvironmentMessage {
            Success = true,
            Version = 1,
            Environment = new EnvironmentData {
                IsDefault = true,
                DayLength = 14400,
                DayOffset = 57600,
                DayCycle = SampleDayCycle(),
            },
        };
        string summary = EnvironmentDiagnostics.Summarize("region", "Susukino", message);
        if (!summary.StartsWith("environment: scope=region region=Susukino"))
            throw new Exception(summary);
        if (!summary.Contains("isDefault=True")) throw new Exception(summary);
        if (!summary.Contains("dayLength=14400")) throw new Exception(summary);
    }

    static void TestSafeName() {
        if (EnvironmentDiagnostics.SafeName("Tokyo MainLand") != "Tokyo_MainLand")
            throw new Exception("spaces should be folded");
        if (EnvironmentDiagnostics.SafeName("123e4567-e89b-12d3-a456-426614174000") != "(hidden)")
            throw new Exception("uuid-like names should be hidden");
        if (EnvironmentDiagnostics.SafeName("") != "(empty)")
            throw new Exception("empty name");
        if (EnvironmentDiagnostics.SafeName("a\nb=c") != "a_b_c")
            throw new Exception("newlines and = should be folded");
        if (EnvironmentDiagnostics.SafeName("a\u001b[31mb\u0007c") != "a_[31mb_c")
            throw new Exception("control characters should be folded");
    }

    static void TestStringsNotLeaked() {
        string summary = EnvironmentDiagnostics.SummarizeOsd(SampleDayCycle());
        if (summary.Contains("secret-ish-value"))
            throw new Exception("string values other than name must not leak: " + summary);
    }
}
