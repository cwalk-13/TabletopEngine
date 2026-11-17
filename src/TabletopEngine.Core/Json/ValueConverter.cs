using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TabletopEngine.Core.Json;

/// <summary>Writes only the one field that matters for the value's <see cref="ValueKind"/>,
/// behind a short "kind" tag. docs/engine-design/02-types.md: "Value is a small closed union
/// ... It serializes with a short type tag."</summary>
internal sealed class ValueConverter : JsonConverter<Value>
{
    public override Value Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("Expected an object.");
        }

        ValueKind? kind = null;
        int number = 0;
        string? text = null;
        var entities = ImmutableArray<EntityId>.Empty;
        ImmutableSortedDictionary<string, int>? bag = null;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                break;
            }

            var propertyName = reader.GetString() ?? throw new JsonException("Expected a property name.");
            reader.Read();

            switch (propertyName)
            {
                case "kind":
                    kind = Enum.Parse<ValueKind>(reader.GetString() ?? throw new JsonException("Expected a kind string."), ignoreCase: true);
                    break;
                case "number":
                    number = reader.GetInt32();
                    break;
                case "text":
                    text = reader.GetString();
                    break;
                case "entities":
                    entities = JsonSerializer.Deserialize<ImmutableArray<EntityId>>(ref reader, options);
                    break;
                case "bag":
                    bag = JsonSerializer.Deserialize<ImmutableSortedDictionary<string, int>>(ref reader, options);
                    break;
                default:
                    throw new JsonException($"Unknown Value property '{propertyName}'.");
            }
        }

        if (kind is null)
        {
            throw new JsonException("A Value object requires a \"kind\".");
        }

        return new Value(kind.Value, number, text, entities, bag);
    }

    public override void Write(Utf8JsonWriter writer, Value value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("kind", JsonNamingPolicy.CamelCase.ConvertName(value.Kind.ToString()));

        switch (value.Kind)
        {
            case ValueKind.Number:
                writer.WriteNumber("number", value.Number);
                break;
            case ValueKind.Player:
            case ValueKind.Counter:
            case ValueKind.Zone:
            case ValueKind.Text:
                writer.WriteString("text", value.Text);
                break;
            case ValueKind.Entities:
                writer.WritePropertyName("entities");
                JsonSerializer.Serialize(writer, value.Entities, options);
                break;
            case ValueKind.Bag:
                writer.WritePropertyName("bag");
                JsonSerializer.Serialize(writer, value.Bag, options);
                break;
            default:
                throw new JsonException($"Unknown ValueKind '{value.Kind}'.");
        }

        writer.WriteEndObject();
    }
}
