using System.Globalization;

namespace TabletopEngine.Core;

/// <summary>A seat id from the definition; JSON "hare". Compares ordinally.</summary>
public readonly record struct PlayerId(string Value) : IComparable<PlayerId>
{
    public int CompareTo(PlayerId other) => string.CompareOrdinal(Value, other.Value);
}

/// <summary>JSON "e17"; assigned 1..N in component order. Compares numerically.</summary>
public readonly record struct EntityId(int Value) : IComparable<EntityId>
{
    public int CompareTo(EntityId other) => Value.CompareTo(other.Value);
}

/// <summary>JSON "deck" or "hand:hare". Compares ordinally.</summary>
public readonly record struct ZoneId(string Value) : IComparable<ZoneId>
{
    public int CompareTo(ZoneId other) => string.CompareOrdinal(Value, other.Value);
}

/// <summary>The "eN" string form shared by EntityId's plain converter and its dictionary-key converter.</summary>
internal static class EntityIdFormat
{
    public static string Format(EntityId id) => "e" + id.Value.ToString(CultureInfo.InvariantCulture);

    public static EntityId Parse(string text) =>
        TryParse(text, out var id) ? id : throw new FormatException($"'{text}' is not a valid entity id; expected \"eN\".");

    public static bool TryParse(string text, out EntityId id)
    {
        if (text.Length >= 2 && text[0] == 'e' &&
            int.TryParse(text.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
        {
            id = new EntityId(value);
            return true;
        }

        id = default;
        return false;
    }
}
