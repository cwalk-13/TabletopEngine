using System.Collections.Immutable;
using TabletopEngine.Definitions;

namespace TabletopEngine.Core;

/// <summary>The engine for one compiled definition: new games, legality, applying actions and
/// replay. Built by <see cref="Load"/>; pure functions of the state it is handed.
/// docs/engine-design/02-types.md, "Engine surface".</summary>
/// <remarks>Slice 3 provides <see cref="NewGame"/>, <see cref="LegalActions"/>,
/// <see cref="CheckLegal"/>, <see cref="Apply"/> and <see cref="Replay"/>. Slice 8 adds the view
/// layer: <see cref="View"/>, <see cref="ViewEvents"/>, <see cref="Inspect"/> and
/// <see cref="Describe"/>.</remarks>
public sealed class GameEngine
{
    internal GameEngine(CompiledGame compiled) => Compiled = compiled;

    internal CompiledGame Compiled { get; }

    public GameDefinition Definition => Compiled.Def;

    public string DefinitionHash => Compiled.Hash;

    public LimitsDef Limits => Compiled.Limits;

    /// <summary>The semantic validation an editor can run without TabletopEngine.Core. Forwarded
    /// to the Definitions-side validator so there is one check table. docs/engine-design/01-design.md,
    /// Static validation.</summary>
    public static ValidationReport Validate(GameDefinition def) => DefinitionValidator.Validate(def);

    /// <summary>Validates, then compiles. The engine is null exactly when the report has errors.</summary>
    public static LoadResult Load(GameDefinition def, EngineOptions? options = null)
    {
        var report = Validate(def);
        if (!report.IsValid)
        {
            return new LoadResult(null, report);
        }

        return new LoadResult(new GameEngine(GameLoader.Compile(def, options)), report);
    }

    public GameState NewGame(GameSetup setup) => Machine.NewGame(Compiled, setup);

    public ImmutableArray<GameAction> LegalActions(GameState state) => Legal.Actions(Compiled, state);

    public Legality CheckLegal(GameState state, GameAction action) => Legal.Check(Compiled, state, action);

    public ApplyResult Apply(GameState state, GameAction action) => Machine.Apply(Compiled, state, action);

    /// <summary>Projects the state to what one seat may see: hidden zone contents, entities and log
    /// args are redacted. A pure function of the state. docs/engine-design/06-core-loop.md, "The
    /// view".</summary>
    public PlayerView View(GameState state, PlayerId viewer) => ViewBuilder.Project(Compiled, state, viewer);

    /// <summary>Redacts an <see cref="Apply"/> event stream for one seat: an event it is not in the
    /// audience of keeps its shape but loses its entity ids. docs/engine-design/06-core-loop.md,
    /// "ViewEvents".</summary>
    public ImmutableArray<GameEvent> ViewEvents(ImmutableArray<GameEvent> events, PlayerId viewer) =>
        ViewBuilder.Redact(events, viewer);

    /// <summary>The omniscient view for designers and debugging: the full state plus the live
    /// triggers and cost modifiers and a readable stack. Never for agents.</summary>
    public StateInspection Inspect(GameState state) => ViewBuilder.Inspect(Compiled, state);

    /// <summary>A short human label for an action, for UIs and the CLI.</summary>
    public string Describe(GameState state, GameAction action) => ViewBuilder.Describe(Compiled, state, action);

    /// <summary>Replays a record from a fresh <see cref="NewGame"/>, hashing after every applied
    /// action and checking any checkpoints. <see cref="ReplayResult.DivergedAt"/> is the index of
    /// the first action that failed to apply or whose checkpoint mismatched, else null.</summary>
    public ReplayResult Replay(GameRecord record)
    {
        var state = Machine.NewGame(Compiled, record.Setup);
        var hashes = ImmutableArray.CreateBuilder<string>(record.Actions.Length);
        int? divergedAt = null;

        for (var i = 0; i < record.Actions.Length; i++)
        {
            var result = Machine.Apply(Compiled, state, record.Actions[i]);
            if (result.Status != ApplyStatus.Applied)
            {
                divergedAt = i;
                break;
            }

            state = result.State;
            var hash = GameJson.Hash(state);
            hashes.Add(hash);

            if (record.Checkpoints.TryGetValue(state.Seq, out var expected) && !string.Equals(expected, hash, StringComparison.Ordinal))
            {
                divergedAt = i;
                break;
            }
        }

        return new ReplayResult(state, hashes.ToImmutable(), divergedAt);
    }
}
