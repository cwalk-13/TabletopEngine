using System.Text.Json.Nodes;

namespace TabletopEngine.Definitions.Tests;

public class SchemaExportTests
{
    [Fact]
    public void ExportsAnObjectWithEveryTopLevelSection()
    {
        var schema = DefinitionJson.ExportSchema();

        Assert.IsType<JsonObject>(schema);
        var obj = (JsonObject)schema;
        Assert.Equal("object", (string?)obj["type"]);

        var properties = Assert.IsType<JsonObject>(obj["properties"]);
        foreach (var section in new[] { "game", "limits", "counters", "zones", "entities", "actions", "flow", "setup", "scoring", "checks" })
        {
            Assert.True(properties.ContainsKey(section), $"Schema is missing section '{section}'.");
        }
    }

    [Fact]
    public void EffectDefinitionListsEveryOpName()
    {
        var schema = (JsonObject)DefinitionJson.ExportSchema();
        var effectDef = (JsonObject)schema["$defs"]!["effect"]!;
        var opEnum = (JsonArray)effectDef["properties"]!["op"]!["enum"]!;

        var names = opEnum.Select(n => (string)n!).ToHashSet();
        foreach (var op in OpCatalog.All)
        {
            Assert.Contains(op.Name, names);
        }
    }
}
