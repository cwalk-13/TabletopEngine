using System.Text.Json;
using System.Text.Json.Serialization;

namespace TabletopEngine.Core.Json;

/// <summary>Reads and writes the string form, both as a plain value and as a dictionary key.
/// docs/engine-design/02-types.md, Conventions: "Each id has a converter that reads and
/// writes the string form, including as a dictionary key."</summary>
internal sealed class PlayerIdConverter : JsonConverter<PlayerId>
{
    public override PlayerId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(reader.GetString() ?? throw new JsonException("Expected a player id string."));

    public override void Write(Utf8JsonWriter writer, PlayerId value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Value);

    public override PlayerId ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(reader.GetString() ?? throw new JsonException("Expected a player id property name."));

    public override void WriteAsPropertyName(Utf8JsonWriter writer, PlayerId value, JsonSerializerOptions options) =>
        writer.WritePropertyName(value.Value);
}

internal sealed class EntityIdConverter : JsonConverter<EntityId>
{
    public override EntityId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        EntityIdFormat.Parse(reader.GetString() ?? throw new JsonException("Expected an entity id string."));

    public override void Write(Utf8JsonWriter writer, EntityId value, JsonSerializerOptions options) =>
        writer.WriteStringValue(EntityIdFormat.Format(value));

    public override EntityId ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        EntityIdFormat.Parse(reader.GetString() ?? throw new JsonException("Expected an entity id property name."));

    public override void WriteAsPropertyName(Utf8JsonWriter writer, EntityId value, JsonSerializerOptions options) =>
        writer.WritePropertyName(EntityIdFormat.Format(value));
}

internal sealed class ZoneIdConverter : JsonConverter<ZoneId>
{
    public override ZoneId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(reader.GetString() ?? throw new JsonException("Expected a zone id string."));

    public override void Write(Utf8JsonWriter writer, ZoneId value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.Value);

    public override ZoneId ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        new(reader.GetString() ?? throw new JsonException("Expected a zone id property name."));

    public override void WriteAsPropertyName(Utf8JsonWriter writer, ZoneId value, JsonSerializerOptions options) =>
        writer.WritePropertyName(value.Value);
}
