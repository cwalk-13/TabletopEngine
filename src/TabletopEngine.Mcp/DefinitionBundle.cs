using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json.Nodes;
using TabletopEngine.Definitions;

namespace TabletopEngine.Mcp;

/// <summary>The edit engine's representation (see build log, M1 fork): a definition is edited
/// through its <b>canonical JSON bundle</b> — <c>DefinitionJson.WriteDefinition(def)</c> parsed to a
/// node tree — and read back with <c>DefinitionJson.ReadDefinition</c>. The node-tree path is exactly
/// the validator's diagnostic-path scheme (docs/engine-reference/03-authoring.md §10 /
/// DefinitionValidator + DefinitionReader): map sections by key, array sections by index, effect
/// trees by op path (<c>.../steps/1</c>, <c>.../then</c>, <c>.../options/0/effect</c>). So one
/// navigator serves list/read/write/delete, and a validation error lands at the same path the agent
/// edited. The canonical bundle (DefinitionWriter.WriteBundle) always carries all 17 section keys —
/// empty sections as <c>[]</c>/<c>{}</c> — so a containing section is always present to write into.</summary>
internal static class DefinitionBundle
{
    // The section classes, mirroring DefinitionReader. One-file sections are a single element at the
    // section path itself; array/map sections hold many elements addressed by index / key.
    public static readonly ImmutableArray<string> OneFileSections =
        ["game", "limits", "flow", "setup", "scoring", "checks"];

    public static readonly ImmutableArray<string> ArraySections =
        ["counters", "zones", "actions", "rules"];

    public static readonly ImmutableArray<string> MapSections =
        ["counterGroups", "tables", "selectors", "archetypes", "entities", "events", "procedures"];

    public enum EditOutcome { Ok, ParentMissing, NotNavigable, KeyMissing, IndexOutOfRange, BadIndex }

    public static bool IsKnownSection(string section) =>
        OneFileSections.Contains(section) || ArraySections.Contains(section) || MapSections.Contains(section);

    /// <summary>The definition as its canonical bundle node tree (all 17 section keys present).</summary>
    public static JsonObject ToBundle(GameDefinition def) =>
        JsonNode.Parse(DefinitionJson.WriteDefinition(def)) as JsonObject
        ?? throw new InvalidOperationException("WriteDefinition did not produce a JSON object.");

    /// <summary>Read an edited bundle back to a GameDefinition through the trusted parser (as one
    /// bundled file — so there is no stray-file gotcha and nothing touches disk).</summary>
    public static GameDefinition FromBundle(JsonObject bundle, out ValidationReport parse)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["definition.json"] = bundle.ToJsonString(),
        };
        return DefinitionJson.ReadDefinition(map, out parse);
    }

    public static string[] ParsePath(string path) => path.Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The element paths of a definition, grouped by section in canonical bundle order.</summary>
    public static IReadOnlyList<(string Section, ImmutableArray<string> Paths)> Elements(JsonObject bundle)
    {
        var result = new List<(string, ImmutableArray<string>)>();
        foreach (var (section, node) in bundle)
        {
            result.Add((section, SectionPaths(section, node)));
        }

        return result;
    }

    private static ImmutableArray<string> SectionPaths(string section, JsonNode? node)
    {
        if (OneFileSections.Contains(section))
        {
            return [section];
        }

        return node switch
        {
            JsonArray array => [.. Enumerable.Range(0, array.Count).Select(i => $"{section}/{i}")],
            JsonObject obj => [.. obj.Select(kv => $"{section}/{kv.Key}")],
            _ => [],
        };
    }

    // ---- navigation --------------------------------------------------------------------------

    /// <summary>The node at a path, or null if any segment is missing or not navigable.</summary>
    public static JsonNode? Resolve(JsonObject bundle, IReadOnlyList<string> segments)
    {
        JsonNode? current = bundle;
        foreach (var segment in segments)
        {
            current = Step(current, segment);
            if (current is null)
            {
                return null;
            }
        }

        return current;
    }

    private static JsonNode? Step(JsonNode? node, string segment) => node switch
    {
        JsonObject obj => obj.TryGetPropertyValue(segment, out var child) ? child : null,
        JsonArray array => int.TryParse(segment, out var i) && i >= 0 && i < array.Count ? array[i] : null,
        _ => null,
    };

    /// <summary>Create or replace the node at a path (append to an array when index == count).</summary>
    public static EditOutcome SetAt(JsonObject bundle, IReadOnlyList<string> segments, JsonNode? value)
    {
        if (segments.Count == 0)
        {
            return EditOutcome.BadIndex;
        }

        var parent = Resolve(bundle, segments.Take(segments.Count - 1).ToArray());
        var last = segments[^1];
        switch (parent)
        {
            case JsonObject obj:
                obj[last] = value;
                return EditOutcome.Ok;
            case JsonArray array:
                if (!int.TryParse(last, out var i) || i < 0)
                {
                    return EditOutcome.BadIndex;
                }

                if (i < array.Count)
                {
                    array[i] = value;
                    return EditOutcome.Ok;
                }

                if (i == array.Count)
                {
                    array.Add(value);
                    return EditOutcome.Ok;
                }

                return EditOutcome.IndexOutOfRange;
            case null:
                return EditOutcome.ParentMissing;
            default:
                return EditOutcome.NotNavigable;
        }
    }

    /// <summary>Remove the node at a path.</summary>
    public static EditOutcome DeleteAt(JsonObject bundle, IReadOnlyList<string> segments)
    {
        if (segments.Count == 0)
        {
            return EditOutcome.BadIndex;
        }

        var parent = Resolve(bundle, segments.Take(segments.Count - 1).ToArray());
        var last = segments[^1];
        switch (parent)
        {
            case JsonObject obj:
                return obj.Remove(last) ? EditOutcome.Ok : EditOutcome.KeyMissing;
            case JsonArray array:
                if (!int.TryParse(last, out var i) || i < 0)
                {
                    return EditOutcome.BadIndex;
                }

                if (i >= array.Count)
                {
                    return EditOutcome.IndexOutOfRange;
                }

                array.RemoveAt(i);
                return EditOutcome.Ok;
            case null:
                return EditOutcome.ParentMissing;
            default:
                return EditOutcome.NotNavigable;
        }
    }
}
