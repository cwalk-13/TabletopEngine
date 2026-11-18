using TabletopEngine.Core;

namespace TabletopEngine.Testing;

/// <summary>Replays a <see cref="GameRecord"/> from a fresh <c>NewGame</c>, hashing after every
/// applied action and checking any checkpoints. Because <c>Apply</c> is deterministic, a saved
/// record is a complete, exact reproduction: a fuzz failure's record replays to the same failure.
/// docs/engine-design/01-design.md, "Replay tests".</summary>
public static class Replayer
{
    public static ReplayResult Replay(GameEngine engine, GameRecord record) => engine.Replay(record);
}
