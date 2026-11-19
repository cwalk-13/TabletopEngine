using TabletopEngine.Core;
using TabletopEngine.Testing;

namespace EverdellDuo.Tests;

/// <summary>Slice 11 golden master: one recorded competitive Everdell Duo game replays to identical
/// per-action checkpoints and a pinned final-state hash, and the recording reproduces from its seed.
/// docs/engine-design/07-build-order.md slice 11 ("One recorded competitive game passes its
/// checkpoints and final-state hash").</summary>
public class GoldenMasterTests
{
    private const ulong Seed = 20261118;
    // Re-recorded in slice 15 when checks.metrics was added to the definition (metrics do not change
    // play — the 170 actions are identical — only the embedded definition hash and the derived hashes).
    private const string FinalHash = "04d58a3ebe7ab9d5971aade9cc464d4bbf301cb883d8420f486c00787aee2f58";

    private static string GoldenPath() => Path.Combine(AppContext.BaseDirectory, "golden.record.json");

    [Fact]
    public void TheCommittedGoldenGameReplaysToItsCheckpointsAndFinalHash()
    {
        var engine = EverdellGame.Load();
        var record = GameJson.ReadRecord(File.ReadAllText(GoldenPath()));

        Assert.Equal(engine.DefinitionHash, record.DefinitionHash);   // golden is for this definition
        Assert.True(record.Checkpoints.Count > 0, "golden record carries per-action checkpoints");

        var replay = Replayer.Replay(engine, record);
        Assert.Null(replay.DivergedAt);                               // every checkpoint and byte matched
        Assert.Equal(FinalHash, GameJson.Hash(replay.State));         // pinned final-state hash

        Assert.NotNull(replay.State.Result);                          // a finished competitive game
        Assert.Equal(2, replay.State.Result!.Scores.Count);
    }

    [Fact]
    public void TheGoldenRecordReproducesFromItsSeed()
    {
        var engine = EverdellGame.Load();
        var fresh = Simulator.Play(engine, new GameSetup(Seed, EverdellGame.NoOptions),
            Simulator.RandomAgents(engine, Seed), new SimOptions(RoundTripEvery: 1, CheckpointEvery: 1));

        // Deterministic: a fresh play of the same seed is byte-identical to the committed golden.
        Assert.Equal(File.ReadAllText(GoldenPath()), GameJson.WriteRecord(fresh));
    }
}
