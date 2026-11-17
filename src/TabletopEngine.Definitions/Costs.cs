using System.Collections.Immutable;

namespace TabletopEngine.Definitions;

public sealed record GiveUp(Target From, ZoneRef To, int Count, EntityRef? Under);

public sealed record Cost(ImmutableSortedDictionary<string, int> Counters, ImmutableArray<GiveUp> GiveUp);

public sealed record Charge(HolderRef From, string Counter, int Amount);

public sealed record Price(ImmutableArray<Charge> Counters, ImmutableArray<GiveUp> GiveUp);

/// <summary>Keyed on "type": reduce | substitute | replace.</summary>
public abstract record CostChange;

public sealed record ReduceCost(ImmutableSortedDictionary<string, int> Counters, int Any) : CostChange;

public sealed record SubstituteCost(string Group, int Count) : CostChange;

public sealed record ReplaceCost(Cost With) : CostChange;
