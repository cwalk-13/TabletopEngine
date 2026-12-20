using System.Collections.Generic;
using System.Linq;
using TabletopEngine.Definitions;

namespace TabletopEngine.Mcp;

/// <summary>One authoring session: a live in-memory definition plus its provenance and the hash
/// that pins which version a read/validate result belongs to (01-authoring-server.md §3). The
/// hash is recomputed on every mutation.</summary>
internal sealed class Workspace
{
    public required string Id { get; init; }
    public required GameDefinition Definition { get; set; }
    public string? Origin { get; set; }
    public required string Hash { get; set; }
    public ValidationReport? LastParse { get; set; }
    public ValidationReport? LastValidate { get; set; }
    public bool Dirty { get; set; }
}

/// <summary>The process-wide workspace registry. A single gate serializes all tool operations,
/// which is ample for the single-user stdio server M1 targets (no long-running tool yet); later
/// slices with slow fuzz/balance runs may want finer locking. <see cref="Gate"/> is reentrant, so a
/// tool may hold it across a whole read-edit-revalidate operation and still call the registry.</summary>
internal static class WorkspaceStore
{
    public static object Gate { get; } = new();

    private static readonly Dictionary<string, Workspace> Map = new(StringComparer.Ordinal);
    private static int _counter;

    public static string NewId()
    {
        lock (Gate)
        {
            return $"ws-{++_counter}";
        }
    }

    public static void Add(Workspace workspace)
    {
        lock (Gate)
        {
            Map[workspace.Id] = workspace;
        }
    }

    public static bool TryGet(string id, out Workspace workspace)
    {
        lock (Gate)
        {
            return Map.TryGetValue(id, out workspace!);
        }
    }

    public static bool Remove(string id)
    {
        lock (Gate)
        {
            return Map.Remove(id);
        }
    }

    public static IReadOnlyList<Workspace> Snapshot()
    {
        lock (Gate)
        {
            return Map.Values.ToList();
        }
    }
}
