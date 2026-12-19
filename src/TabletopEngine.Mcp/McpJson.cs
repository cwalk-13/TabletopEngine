using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace TabletopEngine.Mcp;

/// <summary>The one JSON contract every tool result is written with. It mirrors the engine's house
/// style (docs/engine-reference/01-api.md, "JSON is camelCase and strict"): camelCase property
/// names, enums as camelCase strings, nulls omitted, and compact — no indentation, so a result is
/// deterministic. Tool payloads are the small DTOs declared in this project; an engine record that
/// already has a canonical form (BalanceReport.ToJson, GameJson.WriteRecord) is embedded verbatim
/// as a parsed node, never re-serialized through these options.</summary>
internal static class McpJson
{
    public static JsonSerializerOptions Options { get; } = Build();

    /// <summary>Serialize a payload to a node in the house style — used for both the text block and
    /// the structured content of a result.</summary>
    public static JsonNode ToNode<T>(T value) =>
        JsonSerializer.SerializeToNode(value, Options)
        ?? throw new InvalidOperationException("A tool payload serialized to a null JSON node.");

    private static JsonSerializerOptions Build()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = false,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}
