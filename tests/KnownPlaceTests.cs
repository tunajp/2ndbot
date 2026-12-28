using SecondBot.Client;
using LibreMetaverse;

// 既知場所名テレポ (issue #163 第3段階)。Askable な場所だけが
// 候補になり、別名優先表示・内容ハッシュID・照合の前提を確認する。
public class KnownPlaceTests {
    private static string WriteConfig(string root, string places) {
        string path = Path.Combine(root, "patrol.json");
        File.WriteAllText(path,
            "{\"Enabled\":false,\"Places\":[" + places + "]}");
        return path;
    }

    [Fact]
    public void OnlyAskablePlacesAreKnown() {
        string root = Path.Combine(Path.GetTempPath(),
            "2ndbot-known-place-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            var patrol = new Patrol(WriteConfig(root,
                "{\"Name\":\"いつもの場所\",\"Sim\":\"RegionA\",\"X\":10,\"Y\":20,\"Z\":30,\"Askable\":true,\"Aliases\":[\"いつもの\"]},"
                + "{\"Name\":\"秘密の場所\",\"Sim\":\"RegionB\",\"X\":10,\"Y\":20,\"Z\":30},"
                + "{\"Name\":\"壊れた場所\",\"Sim\":\"RegionC\",\"X\":999,\"Y\":20,\"Z\":30,\"Askable\":true}"));
            var places = patrol.KnownPlaces();
            Assert.Single(places);
            Assert.Equal("いつもの", places[0].DisplayName);
            Assert.Equal("RegionA/10/20/30", places[0].Destination);
            Assert.NotEqual(UUID.Zero, places[0].Id);
            Assert.Equal(places[0].Destination,
                patrol.KnownPlaceById(places[0].Id)?.Destination);
            Assert.Null(patrol.KnownPlaceById(UUID.Zero));
        } finally {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void PlaceIdChangesWhenConfigChanges() {
        string root = Path.Combine(Path.GetTempPath(),
            "2ndbot-known-place-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try {
            string path = WriteConfig(root,
                "{\"Name\":\"場所\",\"Sim\":\"RegionA\",\"X\":10,\"Y\":20,\"Z\":30,\"Askable\":true}");
            var first = new Patrol(path).KnownPlaces()[0];
            Assert.Equal(first.Id, new Patrol(path).KnownPlaces()[0].Id);
            WriteConfig(root,
                "{\"Name\":\"場所\",\"Sim\":\"RegionA\",\"X\":11,\"Y\":20,\"Z\":30,\"Askable\":true}");
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
            var patrol = new Patrol(path);
            Assert.NotEqual(first.Id, patrol.KnownPlaces()[0].Id);
            Assert.Null(patrol.KnownPlaceById(first.Id));
        } finally {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void MatchAliasesUsesNameAliasAndSim() {
        var id1 = new UUID("11111111-1111-1111-1111-111111111111");
        var id2 = new UUID("22222222-2222-2222-2222-222222222222");
        var source = new[] {
            ("いつもの", (IReadOnlyList<string>)new[] { "いつもの場所", "RegionA", "いつもの" }, id1),
            ("ダンスフロア", (IReadOnlyList<string>)new[] { "ダンスフロア", "RegionB" }, id2),
        };
        Assert.Equal("いつもの",
            ParameterCandidates.MatchAliases("いつもの場所", source).Single?.Name);
        Assert.Equal("いつもの",
            ParameterCandidates.MatchAliases("regiona", source).Single?.Name);
        Assert.Equal(ParameterCandidates.MatchStatus.PartialUnique,
            ParameterCandidates.MatchAliases("ダンス", source).Status);
        Assert.Equal(ParameterCandidates.MatchStatus.TooShort,
            ParameterCandidates.MatchAliases("い", source).Status);
        Assert.Equal(ParameterCandidates.MatchStatus.None,
            ParameterCandidates.MatchAliases("存在しない場所", source).Status);
        var summary = ParameterCandidates.Summary("teleportCommand",
            new ParameterCandidates.Candidate("c0", id1, "いつもの"));
        Assert.Equal("テレポート先: いつもの", summary.Ja);
        Assert.DoesNotContain("RegionA", summary.Ja + summary.En);
    }
}
