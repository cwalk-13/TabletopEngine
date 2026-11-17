namespace TabletopEngine.Definitions.Tests;

/// <summary>docs/engine-design/07-build-order.md slice 2: "The Nim fixture... parse[s] and
/// round-trip[s]." The fixture lives at games/nim, split across five files, to exercise the
/// folder loader's merge as well as the per-type readers.</summary>
public class NimFixtureTests
{
    private static string NimFolder()
    {
        var dir = AppContext.BaseDirectory;
        for (var d = new DirectoryInfo(dir); d is not null; d = d.Parent)
        {
            var candidate = Path.Combine(d.FullName, "games", "nim");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("Could not find games/nim above " + dir);
    }

    [Fact]
    public void ParsesWithNoDiagnostics()
    {
        var def = DefinitionJson.ReadDefinitionFolder(NimFolder(), out var report);

        Assert.Empty(report.Diagnostics);
        Assert.True(report.IsValid);
        Assert.Equal("nim", def.Game.Id);
        Assert.Equal(new[] { "a", "b" }, def.Game.Seats.ToArray());
        Assert.Equal(2, def.Counters.Length);
        Assert.Single(def.Actions);
        Assert.Equal("play", def.Flow.Start);
    }

    [Fact]
    public void ValidatesCleanly()
    {
        var def = DefinitionJson.ReadDefinitionFolder(NimFolder(), out _);

        var report = DefinitionJson.Validate(def);

        Assert.True(report.IsValid);
        Assert.Empty(report.Diagnostics);
    }

    [Fact]
    public void RoundTripsByHash()
    {
        var def = DefinitionJson.ReadDefinitionFolder(NimFolder(), out _);
        var hash1 = DefinitionJson.HashDefinition(def);

        var bundled = DefinitionJson.WriteDefinition(def);
        var reread = DefinitionJson.ReadDefinition(new Dictionary<string, string> { ["bundle.json"] = bundled }, out var report);
        var hash2 = DefinitionJson.HashDefinition(reread);

        Assert.Empty(report.Diagnostics);
        Assert.Equal(hash1, hash2);
    }

    [Fact]
    public void WriteDefinitionFilesRoundTrips()
    {
        var def = DefinitionJson.ReadDefinitionFolder(NimFolder(), out _);
        var hash1 = DefinitionJson.HashDefinition(def);

        var files = DefinitionJson.WriteDefinitionFiles(def);
        var reread = DefinitionJson.ReadDefinition(files, out var report);

        Assert.Empty(report.Diagnostics);
        Assert.Equal(hash1, DefinitionJson.HashDefinition(reread));
    }
}
