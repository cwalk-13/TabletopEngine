using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using static TabletopEngine.Definitions.Json.JsonReading;

namespace TabletopEngine.Definitions.Json;

/// <summary>Merges a folder (or an in-memory path -> JSON map) of definition files into one
/// GameDefinition. docs/engine-design/04-definition-schema.md, "Files and merging".</summary>
internal static class DefinitionReader
{
    private static readonly string[] OneFileSections = ["game", "limits", "flow", "setup", "scoring", "checks"];
    private static readonly string[] ArraySections = ["counters", "zones", "actions", "rules"];
    private static readonly string[] MapSections = ["counterGroups", "tables", "selectors", "archetypes", "entities", "events", "procedures"];

    private static readonly JsonDocumentOptions ParseOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static (GameDefinition Definition, ValidationReport Report) ReadFolder(string folderPath)
    {
        var byPath = ImmutableSortedDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(folderPath, "*.json", SearchOption.AllDirectories))
        {
            byPath[Path.GetRelativePath(folderPath, file).Replace('\\', '/')] = File.ReadAllText(file);
        }

        return Read(byPath.ToImmutable());
    }

    public static (GameDefinition Definition, ValidationReport Report) Read(IReadOnlyDictionary<string, string> jsonByPath)
    {
        var ctx = new ParseContext();
        var merged = new JsonObject();
        foreach (var section in ArraySections)
        {
            merged[section] = new JsonArray();
        }

        foreach (var section in MapSections)
        {
            merged[section] = new JsonObject();
        }

        var oneFileOwner = new List<(string Section, string File)>();
        var fileNames = jsonByPath.Keys.ToList();
        fileNames.Sort(StringComparer.Ordinal);

        foreach (var fileName in fileNames)
        {
            JsonNode? top;
            try
            {
                top = JsonNode.Parse(jsonByPath[fileName], documentOptions: ParseOptions);
            }
            catch (JsonException ex)
            {
                ctx.Error("structure.parseError", fileName, ex.Message, fileName, LineOf(ex), ColumnOf(ex));
                continue;
            }

            if (top is not JsonObject fileObj)
            {
                ctx.Error("structure.expectedObject", fileName, $"'{fileName}' must contain a single JSON object.");
                continue;
            }

            MergeFile(fileName, fileObj, merged, oneFileOwner, ctx);
        }

        var definition = Build(merged, ctx);
        return (definition, new ValidationReport([..ctx.Diagnostics]));
    }

    private static int? LineOf(JsonException ex) => ex.LineNumber is { } l ? (int)l + 1 : null;

    private static int? ColumnOf(JsonException ex) => ex.BytePositionInLine is { } c ? (int)c + 1 : null;

    private static void MergeFile(string fileName, JsonObject fileObj, JsonObject merged, List<(string Section, string File)> oneFileOwner, ParseContext ctx)
    {
        foreach (var (key, value) in fileObj)
        {
            if (value is null)
            {
                continue;
            }

            if (Array.IndexOf(OneFileSections, key) >= 0)
            {
                var ownerIndex = oneFileOwner.FindIndex(p => p.Section == key);
                if (ownerIndex >= 0)
                {
                    ctx.Error("structure.duplicateSection", key, $"Section '{key}' is declared in both '{oneFileOwner[ownerIndex].File}' and '{fileName}'; it may appear in one file only.");
                    continue;
                }

                oneFileOwner.Add((key, fileName));
                merged[key] = value.DeepClone();
            }
            else if (Array.IndexOf(ArraySections, key) >= 0)
            {
                if (value is not JsonArray array)
                {
                    ctx.Error("structure.expectedArray", key, $"Section '{key}' in '{fileName}' must be an array.");
                    continue;
                }

                var target = (JsonArray)merged[key]!;
                foreach (var item in array)
                {
                    target.Add(item?.DeepClone());
                }
            }
            else if (Array.IndexOf(MapSections, key) >= 0)
            {
                if (value is not JsonObject obj)
                {
                    ctx.Error("structure.expectedObject", key, $"Section '{key}' in '{fileName}' must be an object.");
                    continue;
                }

                var target = (JsonObject)merged[key]!;
                foreach (var (subKey, subValue) in obj)
                {
                    if (target.ContainsKey(subKey))
                    {
                        ctx.Error("identity.duplicateId", $"{key}/{subKey}", $"'{subKey}' is defined more than once in '{key}'.");
                        continue;
                    }

                    target[subKey] = subValue?.DeepClone();
                }
            }
            else
            {
                ctx.Error("structure.unknownSection", key, $"Unknown top-level section '{key}' in '{fileName}'.");
            }
        }
    }

    private static GameDefinition Build(JsonObject merged, ParseContext ctx)
    {
        var rawArchetypes = ReadMapBody((JsonObject)merged["archetypes"]!, "archetypes", ctx, (n, p, c) => DefinitionSectionsJson.ReadEntityDef(IdOf(p), n, p, c));
        var rawEntities = ReadMapBody((JsonObject)merged["entities"]!, "entities", ctx, (n, p, c) => DefinitionSectionsJson.ReadEntityDef(IdOf(p), n, p, c));
        var (archetypes, entities) = ArchetypeMerge.Apply(rawArchetypes, rawEntities, ctx);

        return new GameDefinition(
            Game: DefinitionSectionsJson.ReadGameInfo(merged["game"], "game", ctx),
            Limits: DefinitionSectionsJson.ReadLimitsDef(merged["limits"], "limits", ctx),
            Counters: ReadTopArray((JsonArray)merged["counters"]!, "counters", ctx, DefinitionSectionsJson.ReadCounterDef),
            CounterGroups: ReadMapBody((JsonObject)merged["counterGroups"]!, "counterGroups", ctx, ReadStringArray),
            Zones: ReadTopArray((JsonArray)merged["zones"]!, "zones", ctx, DefinitionSectionsJson.ReadZoneDef),
            Tables: ReadMapBody((JsonObject)merged["tables"]!, "tables", ctx, ReadTable),
            Selectors: ReadMapBody((JsonObject)merged["selectors"]!, "selectors", ctx, SelectorJson.ReadSelector),
            Archetypes: archetypes,
            Entities: entities,
            Events: ReadMapBody((JsonObject)merged["events"]!, "events", ctx, DefinitionSectionsJson.ReadEventDef),
            Procedures: ReadMapBody((JsonObject)merged["procedures"]!, "procedures", ctx, DefinitionSectionsJson.ReadProcedureDef),
            Actions: ReadTopArray((JsonArray)merged["actions"]!, "actions", ctx, DefinitionSectionsJson.ReadActionDef),
            Rules: ReadTopArray((JsonArray)merged["rules"]!, "rules", ctx, DefinitionSectionsJson.ReadRuleTrigger),
            Flow: DefinitionSectionsJson.ReadFlowDef(merged["flow"], "flow", ctx),
            Setup: DefinitionSectionsJson.ReadSetupDef(merged["setup"], ctx),
            Scoring: DefinitionSectionsJson.ReadScoringDef(merged["scoring"], "scoring", ctx),
            Checks: DefinitionSectionsJson.ReadChecksDef(merged["checks"], ctx));
    }

    private static string IdOf(string path) => path[(path.LastIndexOf('/') + 1)..];

    private static ImmutableArray<T> ReadTopArray<T>(JsonArray array, string section, ParseContext ctx, Func<JsonNode?, string, ParseContext, T> reader)
    {
        var builder = ImmutableArray.CreateBuilder<T>(array.Count);
        for (var i = 0; i < array.Count; i++)
        {
            builder.Add(reader(array[i], $"{section}/{i}", ctx));
        }

        return builder.ToImmutable();
    }

    private static ImmutableArray<ImmutableArray<int>> ReadTable(JsonNode? node, string path, ParseContext ctx)
    {
        var rows = AsArray(node, path, ctx);
        var builder = ImmutableArray.CreateBuilder<ImmutableArray<int>>(rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = AsArray(rows[i], $"{path}/{i}", ctx);
            var rowBuilder = ImmutableArray.CreateBuilder<int>(row.Count);
            for (var j = 0; j < row.Count; j++)
            {
                rowBuilder.Add(AsInt(row[j], $"{path}/{i}/{j}", ctx));
            }

            builder.Add(rowBuilder.ToImmutable());
        }

        return builder.ToImmutable();
    }

    private static ImmutableArray<string> ReadStringArray(JsonNode? node, string path, ParseContext ctx)
    {
        var array = AsArray(node, path, ctx);
        var builder = ImmutableArray.CreateBuilder<string>(array.Count);
        for (var i = 0; i < array.Count; i++)
        {
            builder.Add(AsString(array[i], $"{path}/{i}", ctx));
        }

        return builder.ToImmutable();
    }
}
