using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TabletopEngine.Core.Json;

/// <summary>
/// System.Text.Json's built-in immutable-dictionary support has no way to supply a key
/// comparer, so a plain <c>string</c>-keyed <see cref="ImmutableSortedDictionary{TKey,TValue}"/>
/// would round-trip through <c>Comparer&lt;string&gt;.Default</c> — which is culture-sensitive,
/// not ordinal (docs/engine-design/01-design.md, Determinism rules #1 and #4). This factory
/// family builds every <c>ImmutableSortedDictionary&lt;TKey,TValue&gt;</c> itself, for whichever
/// TKey the engine actually uses, with an explicit, always-ordinal-or-numeric comparer.
/// </summary>
internal abstract class SortedDictionaryConverterFactory<TKey> : JsonConverterFactory where TKey : notnull
{
    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert.IsGenericType &&
        typeToConvert.GetGenericTypeDefinition() == typeof(ImmutableSortedDictionary<,>) &&
        typeToConvert.GetGenericArguments()[0] == typeof(TKey);

    internal abstract IComparer<TKey> KeyComparer { get; }
    internal abstract TKey ParseKey(string text);
    internal abstract string FormatKey(TKey key);

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        var valueType = typeToConvert.GetGenericArguments()[1];
        var converterType = typeof(SortedDictionaryElementConverter<,>).MakeGenericType(typeof(TKey), valueType);
        return (JsonConverter)Activator.CreateInstance(converterType, this)!;
    }
}

/// <summary>Not nested in <see cref="SortedDictionaryConverterFactory{TKey}"/>: a type nested in
/// an open generic class has both the outer and inner type parameters in its own arity, which
/// trips up <see cref="Type.MakeGenericType"/> when only the inner one (TValue) is known.</summary>
internal sealed class SortedDictionaryElementConverter<TKey, TValue> : JsonConverter<ImmutableSortedDictionary<TKey, TValue>>
    where TKey : notnull
{
    private readonly SortedDictionaryConverterFactory<TKey> _owner;

    public SortedDictionaryElementConverter(SortedDictionaryConverterFactory<TKey> owner) => _owner = owner;

    public override ImmutableSortedDictionary<TKey, TValue> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("Expected an object.");
        }

        var builder = ImmutableSortedDictionary.CreateBuilder<TKey, TValue>(_owner.KeyComparer);
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                break;
            }

            var key = _owner.ParseKey(reader.GetString() ?? throw new JsonException("Expected a property name."));
            reader.Read();
            var value = JsonSerializer.Deserialize<TValue>(ref reader, options)!;
            builder[key] = value;
        }

        return builder.ToImmutable();
    }

    public override void Write(Utf8JsonWriter writer, ImmutableSortedDictionary<TKey, TValue> value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var pair in value)
        {
            writer.WritePropertyName(_owner.FormatKey(pair.Key));
            JsonSerializer.Serialize(writer, pair.Value, options);
        }

        writer.WriteEndObject();
    }
}

internal sealed class StringKeyedSortedDictionaryConverterFactory : SortedDictionaryConverterFactory<string>
{
    internal override IComparer<string> KeyComparer => StringComparer.Ordinal;
    internal override string ParseKey(string text) => text;
    internal override string FormatKey(string key) => key;
}

internal sealed class IntKeyedSortedDictionaryConverterFactory : SortedDictionaryConverterFactory<int>
{
    internal override IComparer<int> KeyComparer => Comparer<int>.Default;
    internal override int ParseKey(string text) => int.Parse(text, CultureInfo.InvariantCulture);
    internal override string FormatKey(int key) => key.ToString(CultureInfo.InvariantCulture);
}

internal sealed class PlayerIdKeyedSortedDictionaryConverterFactory : SortedDictionaryConverterFactory<PlayerId>
{
    internal override IComparer<PlayerId> KeyComparer => Comparer<PlayerId>.Default;
    internal override PlayerId ParseKey(string text) => new(text);
    internal override string FormatKey(PlayerId key) => key.Value;
}

internal sealed class EntityIdKeyedSortedDictionaryConverterFactory : SortedDictionaryConverterFactory<EntityId>
{
    internal override IComparer<EntityId> KeyComparer => Comparer<EntityId>.Default;
    internal override EntityId ParseKey(string text) => EntityIdFormat.Parse(text);
    internal override string FormatKey(EntityId key) => EntityIdFormat.Format(key);
}

internal sealed class ZoneIdKeyedSortedDictionaryConverterFactory : SortedDictionaryConverterFactory<ZoneId>
{
    internal override IComparer<ZoneId> KeyComparer => Comparer<ZoneId>.Default;
    internal override ZoneId ParseKey(string text) => new(text);
    internal override string FormatKey(ZoneId key) => key.Value;
}
