using System.Collections.Immutable;

namespace TabletopEngine.Core;

public sealed record GameSetup(ulong Seed, ImmutableSortedDictionary<string, string> Options);

/// <summary>Primary facts only; anything derivable (legal actions, live triggers, scores) is
/// computed, not stored. docs/engine-design/01-design.md, State shape.</summary>
public sealed record GameState(
    string DefinitionHash,
    GameSetup Setup,
    int Seq,
    RngState Rng,
    FlowState Flow,
    ImmutableSortedDictionary<PlayerId, PlayerState> Players,
    ImmutableSortedDictionary<string, int> Globals,
    ImmutableSortedDictionary<EntityId, Entity> Entities,
    ImmutableSortedDictionary<ZoneId, ImmutableList<EntityId?>> Zones,
    ImmutableList<Frame> Stack,
    ImmutableList<PendingTrigger> Triggers,
    Decision? Decision,
    GameResult? Result,
    ImmutableList<LoggedAction> Log);

public sealed record PlayerState(ImmutableSortedDictionary<string, int> Counters);

public sealed record Entity(
    EntityId Id,
    string Def,
    PlayerId? Owner,
    ZoneId Zone,
    int? Slot,
    EntityId? Host,
    ImmutableSortedDictionary<string, int> Counters);

public enum FlowStage { Entering, Turns, Exiting, Ended }

public sealed record FlowState(
    string Phase,
    FlowStage Stage,
    int Round,
    int Turn,
    PlayerId? Active,
    bool TurnOpen,
    bool MainActionDone,
    int Skips);
