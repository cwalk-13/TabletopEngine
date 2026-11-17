using System.Text.Json.Nodes;

namespace TabletopEngine.Definitions.Json;

/// <summary>A JSON Schema for the definition format, generated from OpCatalog so the list of
/// ops has one source. docs/engine-design/01-design.md, Authoring model: "The engine can
/// export a JSON Schema for the whole format... VS Code then gives completion and inline
/// errors on hand-edited files."</summary>
internal static class SchemaExporter
{
    public static JsonNode Export()
    {
        var opNames = new JsonArray();
        foreach (var op in OpCatalog.All.OrderBy(o => o.Name, StringComparer.Ordinal))
        {
            opNames.Add(op.Name);
        }

        var effectSchema = new JsonObject
        {
            ["type"] = "object",
            ["description"] = "An effect node: { \"op\": <name>, ...fields }. Field shapes are per op; see docs/engine-design/03-op-reference.md.",
            ["required"] = new JsonArray("op"),
            ["properties"] = new JsonObject { ["op"] = new JsonObject { ["enum"] = opNames } },
        };

        return new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["title"] = "TabletopEngine game definition",
            ["type"] = "object",
            ["required"] = new JsonArray("game", "flow", "scoring"),
            ["properties"] = new JsonObject
            {
                ["game"] = SectionSchema("object", "Id, name, version, schema version, seats, entity kinds."),
                ["limits"] = SectionSchema("object", "Step, trigger, stack-depth and action-count budgets."),
                ["counters"] = SectionSchema("array", "Counter declarations."),
                ["counterGroups"] = SectionSchema("object", "Named groups of counter ids."),
                ["zones"] = SectionSchema("array", "Zone declarations."),
                ["tables"] = SectionSchema("object", "Lookup tables of integer rows."),
                ["selectors"] = SectionSchema("object", "Named, reusable selectors."),
                ["archetypes"] = SectionSchema("object", "Partial entity templates merged via \"extends\"."),
                ["entities"] = SectionSchema("object", "Cards, tiles, workers, board spaces - every entity definition."),
                ["events"] = SectionSchema("object", "Game-declared bus events and their payload fields."),
                ["procedures"] = SectionSchema("object", "Reusable, named effects."),
                ["actions"] = SectionSchema("array", "Player actions."),
                ["rules"] = SectionSchema("array", "Game-level triggers with no carrying entity."),
                ["flow"] = SectionSchema("object", "Phases, turn order and end conditions."),
                ["setup"] = SectionSchema("object", "Components and one-time setup effects."),
                ["scoring"] = SectionSchema("object", "Score lines, tiebreakers and the win rule."),
                ["checks"] = SectionSchema("object", "Author assertions and simulation invariants."),
            },
            ["$defs"] = new JsonObject { ["effect"] = effectSchema },
        };
    }

    private static JsonObject SectionSchema(string type, string description) => new() { ["type"] = type, ["description"] = description };
}
