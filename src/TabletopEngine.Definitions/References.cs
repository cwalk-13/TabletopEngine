namespace TabletopEngine.Definitions;

/// <summary>One entity. JSON: "$this", "$it", "$card", "$event.space", "$name" (kept verbatim in
/// Var) - or an object: {"hostOf": ref} or {"the": selector}.</summary>
public sealed record EntityRef(string? Var, EntityRef? HostOf, Selector? The);

/// <summary>A set of entities. JSON: a variable string ("$drawn") or a selector object.</summary>
public sealed record Target(string? Var, Selector? Select);

/// <summary>A player. JSON: "$you", "$opponent", "$active", "$name", "$event.player", a seat id
/// (all kept verbatim in Name) - or an object: {"ownerOf": ref}, {"zoneOwnerOf": ref} or
/// {"opponentOf": player}.</summary>
public sealed record PlayerRef(string? Name, EntityRef? OwnerOf, EntityRef? ZoneOwnerOf, PlayerRef? OpponentOf);

/// <summary>Something that holds counters. JSON: "game", any PlayerRef string, any EntityRef
/// string (kept verbatim in Name, undisambiguated until resolved against context) - or
/// {"player": PlayerRef} / {"entity": EntityRef}.</summary>
public sealed record HolderRef(string? Name, PlayerRef? Player, EntityRef? Entity);

/// <summary>A zone. JSON: "deck", "hand:$you", "city:*" etc. (kept verbatim in Zone) - or
/// {"zone": id, "of": PlayerRef} or {"zoneOf": EntityRef}.</summary>
public sealed record ZoneRef(string? Zone, PlayerRef? Of, EntityRef? ZoneOf);

/// <summary>A counter type. JSON: "berry", or "$r" for a variable that holds exactly one
/// counter - distinguished by a leading "$", the convention used throughout this schema.</summary>
public sealed record CounterRef(string? Id, string? Var);
