using System.Collections.Immutable;

namespace TabletopEngine.Core;

public sealed record GameResult(ImmutableArray<PlayerId> Winners, ImmutableSortedDictionary<PlayerId, ScoreSheet> Scores);

public sealed record ScoreSheet(ImmutableSortedDictionary<string, int> Lines, int Total, ImmutableArray<int> Tiebreakers);
