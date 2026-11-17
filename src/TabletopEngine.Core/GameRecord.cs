using System.Collections.Immutable;

namespace TabletopEngine.Core;

/// <summary>The save format and the bug-report format: a definition hash, the setup, and the
/// action list. <see cref="Checkpoints"/> maps Seq to a state hash and may be empty.</summary>
public sealed record GameRecord(
    string DefinitionHash,
    GameSetup Setup,
    ImmutableArray<GameAction> Actions,
    ImmutableSortedDictionary<int, string> Checkpoints);

public sealed record ReplayResult(GameState State, ImmutableArray<string> Hashes, int? DivergedAt);
