using SecondBot.Client;

internal static class PrimSurveyDiagnosticsTests {
    public static void Run() {
        TestResolveWorldPositions();
        TestClassifyName();
        TestSummarizeDoesNotLeakNames();
    }

    static void TestResolveWorldPositions() {
        var prims = new List<PrimSurveyDiagnostics.PrimNode> {
            new(1, 0, 10, 10, 25),          // root
            new(2, 1, 1, 0, 0.5f),          // child of root
            new(3, 2, 0, 2, 0),             // grandchild
            new(4, 99, 0, 0, 0),            // attached (parent is avatar 99)
            new(5, 42, 0, 0, 0),            // parent unknown
            new(6, 7, 0, 0, 0),             // cycle
            new(7, 6, 0, 0, 0),
        };
        var resolved = PrimSurveyDiagnostics.ResolveWorldPositions(
            prims, new HashSet<uint> { 99 });
        var byId = resolved.ToDictionary(p => p.LocalId);
        if (!byId[1].Resolved || byId[1].X != 10) throw new Exception("root");
        if (!byId[2].Resolved || byId[2].X != 11 || byId[2].Z != 25.5f)
            throw new Exception("child world pos");
        if (!byId[3].Resolved || byId[3].X != 11 || byId[3].Y != 12)
            throw new Exception("grandchild world pos");
        if (!byId[4].Attached) throw new Exception("attached");
        if (byId[5].Resolved) throw new Exception("unknown parent unresolved");
        if (byId[6].Resolved || byId[7].Resolved) throw new Exception("cycle unresolved");
    }

    static void TestClassifyName() {
        if (PrimSurveyDiagnostics.ClassifyName("Wooden Chair") != "seat") throw new Exception("chair");
        if (PrimSurveyDiagnostics.ClassifyName("ダンスパッド") != "dance") throw new Exception("dance");
        if (PrimSurveyDiagnostics.ClassifyName("座布団") != "sit") throw new Exception("sit ja");
        if (PrimSurveyDiagnostics.ClassifyName("") != "empty") throw new Exception("empty");
        if (PrimSurveyDiagnostics.ClassifyName(null) != "empty") throw new Exception("null");
        if (PrimSurveyDiagnostics.ClassifyName("Object") != "other") throw new Exception("other");
    }

    static void TestSummarizeDoesNotLeakNames() {
        string line = PrimSurveyDiagnostics.Summarize(new PrimSurveyDiagnostics.Survey(
            "sim-connected", "ExampleRegion",
            100, 40, 60, 5, 2,
            30, 10, 20, 1,
            3, 1, 1,
            4, 3, 1234,
            new List<string?> { "Secret Chair", "Dance Pad", "Object" }));
        if (!line.StartsWith("intent: prim-survey")) throw new Exception(line);
        if (line.Contains("Secret")) throw new Exception("name leaked: " + line);
        if (!line.Contains("childRatio=0.60")) throw new Exception(line);
        if (!line.Contains("nameSample=3/4")) throw new Exception(line);
        if (!line.Contains("seat:1") || !line.Contains("dance:1")) throw new Exception(line);
    }
}
