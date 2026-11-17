namespace TabletopEngine.Definitions.Tests;

public class OpCatalogTests
{
    [Fact]
    public void HasTwentyFiveOps()
    {
        // docs/engine-design/01-design.md: "There are 25 ops in three groups: the 24 tabled
        // here, plus let."
        Assert.Equal(25, OpCatalog.All.Length);
    }

    [Fact]
    public void NamesAreUnique()
    {
        var names = OpCatalog.All.Select(o => o.Name).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
    }

    [Theory]
    [InlineData("seq", typeof(Seq))]
    [InlineData("gain", typeof(Gain))]
    [InlineData("pay", typeof(Pay))]
    [InlineData("chooseBranch", typeof(ChooseBranch))]
    public void GetReturnsTheRightRecordType(string name, Type expectedType)
    {
        Assert.Equal(expectedType, OpCatalog.Get(name).RecordType);
    }

    [Fact]
    public void GetThrowsForUnknownOp() => Assert.Throws<KeyNotFoundException>(() => OpCatalog.Get("notAnOp"));

    [Fact]
    public void TryGetReturnsNullForUnknownOp() => Assert.Null(OpCatalog.TryGet("notAnOp"));
}
