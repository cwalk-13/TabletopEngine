using System.Collections.Immutable;
using TabletopEngine.Core;
using TabletopEngine.Definitions;

namespace EverdellDuo.Tests;

/// <summary>Shared loading for the Everdell Duo definition. The folder is found by walking up from the
/// test binary to the repo's <c>games/everdell-duo</c>, the same way the slice-9 simulator proof
/// locates <c>games/pig</c>.</summary>
internal static class EverdellGame
{
    internal static readonly ImmutableSortedDictionary<string, string> NoOptions =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    internal static string Folder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "games", "everdell-duo");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException($"Could not find games/everdell-duo above {AppContext.BaseDirectory}");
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
