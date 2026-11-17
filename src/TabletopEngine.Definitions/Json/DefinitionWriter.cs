using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TabletopEngine.Definitions.Json;

/// <summary>Writes a GameDefinition back to JSON: one bundled document, or one file per
/// section. Mirrors DefinitionReader.</summary>
internal static class DefinitionWriter
{
    public static JsonObject WriteBundle(GameDefinition def) => new()
    {
        ["game"] = DefinitionSectionsJson.WriteGameInfo(def.Game),
        ["limits"] = DefinitionSectionsJson.WriteLimitsDef(def.Limits),
        ["counters"] = JsonWriting.WriteArray(def.Counters, DefinitionSectionsJson.WriteCounterDef),
        ["counterGroups"] = JsonWriting.WriteStringMap(def.CounterGroups, JsonWriting.WriteStringArray),
        ["zones"] = JsonWriting.WriteArray(def.Zones, DefinitionSectionsJson.WriteZoneDef),
        ["tables"] = WriteTables(def.Tables),
        ["selectors"] = JsonWriting.WriteStringMap(def.Selectors, SelectorJson.WriteSelector),
        ["archetypes"] = WriteEntityMap(def.Archetypes),
        ["entities"] = WriteEntityMap(def.Entities),
        ["events"] = JsonWriting.WriteStringMap(def.Events, DefinitionSectionsJson.WriteEventDef),
        ["procedures"] = JsonWriting.WriteStringMap(def.Procedures, DefinitionSectionsJson.WriteProcedureDef),
        ["actions"] = JsonWriting.WriteArray(def.Actions, DefinitionSectionsJson.WriteActionDef),
        ["rules"] = JsonWriting.WriteArray(def.Rules, DefinitionSectionsJson.WriteRuleTrigger),
        ["flow"] = DefinitionSectionsJson.WriteFlowDef(def.Flow),
        ["setup"] = DefinitionSectionsJson.WriteSetupDef(def.Setup),
        ["scoring"] = DefinitionSectionsJson.WriteScoringDef(def.Scoring),
        ["checks"] = DefinitionSectionsJson.WriteChecksDef(def.Checks),
    };

    private static JsonObject WriteEntityMap(ImmutableSortedDictionary<string, EntityDef> map)
    {
        var obj = new JsonObject();
        foreach (var (id, e) in map)
        {
            obj[id] = DefinitionSectionsJson.WriteEntityDef(e);
        }

        return obj;
    }

    private static JsonObject WriteTables(ImmutableSortedDictionary<string, ImmutableArray<ImmutableArray<int>>> tables)
    {
        var obj = new JsonObject();
        foreach (var (id, rows) in tables)
        {
            var array = new JsonArray();
            foreach (var row in rows)
            {
                var rowArray = new JsonArray();
                foreach (var value in row)
                {
                    rowArray.Add(JsonValue.Create(value));
                }

                array.Add(rowArray);
            }

            obj[id] = array;
        }

        return obj;
    }

    public static string WriteDefinitionText(GameDefinition def) => WriteBundle(def).ToJsonString(new JsonSerializerOptions { WriteIndented = true });

    public static byte[] WriteCanonicalBytes(GameDefinition def)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = false }))
        {
            WriteBundle(def).WriteTo(writer);
        }

        return stream.ToArray();
    }

    public static ImmutableSortedDictionary<string, string> WriteFiles(GameDefinition def)
    {
        var bundle = WriteBundle(def);
        var builder = ImmutableSortedDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        var options = new JsonSerializerOptions { WriteIndented = true };
        foreach (var (key, value) in bundle)
        {
            if (value is not null)
            {
                builder[$"{key}.json"] = new JsonObject { [key] = value.DeepClone() }.ToJsonString(options);
            }
        }

        return builder.ToImmutable();
    }
}
