using TabletopEngine.Core;
using TabletopEngine.Definitions;

namespace Harmonies.Tests;

/// <summary>Shared loading for the Harmonies spatial-gate definition. The folder is found by walking
/// up from the test binary to the repo's <c>games/harmonies</c>, the same way the other game test
/// projects locate theirs.</summary>
internal static class HarmoniesGame
{
    internal static string Folder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "games", "harmonies");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException($"Could not find games/harmonies above {AppContext.BaseDirectory}");
    }

    internal static GameEngine Load()
    {
        var def = DefinitionJson.ReadDefinitionFolder(Folder(), out var report);
        Assert.True(report.IsValid, string.Join("; ", report.Diagnostics.Select(d => $"{d.Code}@{d.Path}")));
        var load = GameEngine.Load(def);
        Assert.True(load.Report.IsValid, string.Join("; ", load.Report.Diagnostics.Select(d => $"{d.Code}@{d.Path}")));
        return load.Engine!;
    }
}
