using System.Collections.Immutable;

namespace TabletopEngine.Definitions;

public enum CompareOp { Eq, Neq, Lt, Lte, Gt, Gte }

/// <summary>JSON: a bare integer (Eq) or {"gte": expr} etc.</summary>
public sealed record IntMatch(CompareOp Op, Expr Value);

/// <summary>A match over an event's payload. Each field is read according to the event's
/// declared FieldType for that name; see docs/engine-design/04-definition-schema.md,
/// "Ability, by type" footnote. Which of these is set is resolved against that declared type,
/// not purely from the JSON shape (a bare string is ambiguous between Player/Zone/Counter/Text);
/// this slice stores an ambiguous bare string in Text — see build log.</summary>
public sealed record FieldMatch(PlayerRef? Player, Target? Entity, ZoneRef? Zone, string? Text, IntMatch? Number);

public sealed record EventFilter(ImmutableSortedDictionary<string, FieldMatch> Fields);
