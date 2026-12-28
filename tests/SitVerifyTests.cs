using SecondBot.Client;

public class SitVerifyTests {
    // リンクセット: ルート10 - 子11 - 孫12、別リンクセット: ルート20 - 子21
    private static readonly Dictionary<uint, uint> parents = new() {
        [10] = 0, [11] = 10, [12] = 11, [13] = 10,
        [20] = 0, [21] = 20,
    };

    [Theory]
    [InlineData(11u, 11u, "same")]
    // 対象が子プリムでルートに座った形
    [InlineData(11u, 10u, "parent")]
    [InlineData(12u, 10u, "parent")]
    // 対象がルートで座席子プリムに座った形
    [InlineData(10u, 11u, "child")]
    [InlineData(10u, 12u, "child")]
    // 同一リンクセットの別プリム
    [InlineData(11u, 13u, "linkset")]
    [InlineData(13u, 11u, "linkset")]
    // 別リンクセット・座っていない
    [InlineData(11u, 21u, "unrelated")]
    [InlineData(11u, 0u, "none")]
    public void RelationClassifiesLinksetPositions(
            uint target, uint seated, string expected) {
        Assert.Equal(expected, SitVerify.Relation(target, seated, parents));
    }

    [Fact]
    public void SeatedOnTargetCoversLinksetRelationsOnly() {
        Assert.True(SitVerify.IsSeatedOnTarget(SitVerify.Same));
        Assert.True(SitVerify.IsSeatedOnTarget(SitVerify.Parent));
        Assert.True(SitVerify.IsSeatedOnTarget(SitVerify.Child));
        Assert.True(SitVerify.IsSeatedOnTarget(SitVerify.Linkset));
        Assert.False(SitVerify.IsSeatedOnTarget(SitVerify.Unrelated));
        Assert.False(SitVerify.IsSeatedOnTarget(SitVerify.None));
    }

    [Fact]
    public void RelationToleratesCyclesAndMissingPrims() {
        var cyclic = new Dictionary<uint, uint> { [1] = 2, [2] = 1, [3] = 0 };
        Assert.Equal(SitVerify.Parent, SitVerify.Relation(1, 2, cyclic));
        Assert.Equal(SitVerify.Unrelated, SitVerify.Relation(1, 3, cyclic));
        Assert.Equal(SitVerify.Unrelated,
            SitVerify.Relation(99, 11, parents));
        Assert.Equal(SitVerify.None, SitVerify.Relation(0, 0, parents));
    }
}
