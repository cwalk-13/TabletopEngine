using System.Collections.Immutable;
using TabletopEngine.Core;
using TabletopEngine.Definitions;

namespace CrazyEights.Tests;

/// <summary>Shared loading for the Crazy Eights gate definition. The folder is found by walking up
/// from the test binary to the repo's <c>games/crazy-eights</c>, the same way
/// <see cref="EverdellDuo.Tests"/> locates its game folder.</summary>
internal static class CrazyEightsGame
{
    internal static string Folder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "games", "crazy-eights");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException($"Could not find games/crazy-eights above {AppContext.BaseDirectory}");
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
