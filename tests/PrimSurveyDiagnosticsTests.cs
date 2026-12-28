using SecondBot.Client;

internal static class PrimSurveyDiagnosticsTests {
    public static void Run() {
        TestResolveWorldPositions();
        TestResolveWithRotationAndSeatedAvatar();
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

    static void TestResolveWithRotationAndSeatedAvatar() {
        // Z軸90度回転: ローカル+X はワールド+Y になる。
        float s45 = 0.70710678f;
        var prims = new List<PrimSurveyDiagnostics.PrimNode> {
            new(1, 0, 10, 10, 25, 0, 0, s45, s45),   // root, rotated
            new(2, 1, 1, 0, 0.5f),                    // child local +X
            new(3, 0, 100, 50, 25, 0, 0, s45, s45),   // seat prim
        };
        var resolved = PrimSurveyDiagnostics.ResolveWorldPositions(
            prims, new HashSet<uint>());
        var child = resolved.First(p => p.LocalId == 2);
        if (!child.Resolved || Math.Abs(child.X - 10) > 0.001
                || Math.Abs(child.Y - 11) > 0.001
                || Math.Abs(child.Z - 25.5f) > 0.001)
            throw new Exception("rotated child world pos: "
                + child.X + "," + child.Y + "," + child.Z);
        // 座っているアバター: 座席プリムの子として合成される。
        var seated = PrimSurveyDiagnostics.ResolveAvatarWorldPosition(
            3, 1, 0, 0.5f, 0, 0, 0, 1, prims, new HashSet<uint>());
        if (!seated.Resolved || !seated.Seated
                || seated.Source != "parent-chain"
                || Math.Abs(seated.X - 100) > 0.001
                || Math.Abs(seated.Y - 51) > 0.001
                || Math.Abs(seated.Z - 25.5f) > 0.001)
            throw new Exception("seated avatar world pos");
        // 向きも親回転を継ぐ (前方+X がワールド+Y 向きになる)。
        if (Math.Abs(seated.Qz - s45) > 0.001
                || Math.Abs(seated.Qw - s45) > 0.001)
            throw new Exception("seated avatar rotation");
        // 立っているアバターは直接値。
        var standing = PrimSurveyDiagnostics.ResolveAvatarWorldPosition(
            0, 5, 6, 25, 0, 0, 0, 1, prims, new HashSet<uint>());
        if (!standing.Resolved || standing.Seated
                || standing.Source != "direct" || standing.X != 5)
            throw new Exception("standing avatar");
        // 親が見つからない場合は信頼できないとして解決失敗。
        var unresolved = PrimSurveyDiagnostics.ResolveAvatarWorldPosition(
            42, 1, 0, 0, 0, 0, 0, 1, prims, new HashSet<uint>());
        if (unresolved.Resolved || !unresolved.Seated
                || unresolved.Source != "unresolved")
            throw new Exception("unresolved seated avatar");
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
