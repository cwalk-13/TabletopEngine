using System.Collections.Immutable;
using TabletopEngine.Core;
using TabletopEngine.Definitions;
using TabletopEngine.Testing;

return Cli.Run(args);

/// <summary>The text front end: <c>validate | simulate | replay | play</c> over a game folder.
/// Exit code 0 on success, 1 on a failure a CI gate should catch, 2 on a usage error.
/// docs/engine-design/01-design.md, Project layout.</summary>
internal static class Cli
{
    private static readonly ImmutableSortedDictionary<string, string> NoOptions =
        ImmutableSortedDictionary.Create<string, string>(StringComparer.Ordinal);

    public static int Run(string[] args)
    {
        if (args.Length == 0)
        {
            return Usage();
        }

        try
        {
            return args[0] switch
            {
                "validate" => Validate(args),
                "simulate" => Simulate(args),
                "balance" => Balance(args),
                "replay" => Replay(args),
                "play" => Play(args),
                _ => Usage($"Unknown command '{args[0]}'."),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 1;
        }
    }

    private static int Validate(string[] args)
    {
        if (RequirePath(args, out var path) is { } usage)
        {
            return usage;
        }

        var def = DefinitionJson.ReadDefinitionFolder(path, out var parseReport);
        PrintDiagnostics(parseReport);
        if (!parseReport.IsValid)
        {
            return 1;
        }

        var load = GameEngine.Load(def);
        PrintDiagnostics(load.Report);
        if (load.Engine is null)
        {
            return 1;
        }

        Console.WriteLine($"OK: '{def.Game.Id}' validates — {def.Actions.Length} action(s), {def.Entities.Count} entity def(s), hash {load.Engine.DefinitionHash[..12]}…");
        return 0;
    }

    private static int Simulate(string[] args)
    {
        if (LoadEngine(args, out var engine) is { } failure)
        {
            return failure;
        }

        var games = IntFlag(args, "--games", 1_000);
        var seed = UlongFlag(args, "--seed", 1);
        var jobs = IntFlag(args, "--jobs", 0);
        var roundTrip = IntFlag(args, "--roundtrip", 0);

        var options = new FuzzOptions(new SimOptions(RoundTripEvery: roundTrip), Parallelism: jobs);
        var report = Simulator.Fuzz(engine!, games, seed, options);

        Console.WriteLine($"simulated {report.Games} game(s) of '{engine!.Definition.Game.Id}' at seed {seed}");
        Console.WriteLine($"  mean game time : {report.MeanGameMs:0.00} ms (goal {options.GoalMeanGameMs:0.00})");
        Console.WriteLine($"  worst action   : {report.MaxStepsInOneAction} step(s), {report.MaxTriggersInOneAction} trigger(s)");
        Console.WriteLine($"  nodes unreached: {report.NodesNeverReached.Length}");
        foreach (var path in report.NodesNeverReached.Take(20))
        {
            Console.WriteLine($"      {path}");
        }

        if (report.FailureReasons.IsEmpty)
        {
            Console.WriteLine("  failures       : none — clean");
            return 0;
        }

        Console.WriteLine($"  failures       : {report.FailureReasons.Length}");
        foreach (var reason in report.FailureReasons.Take(20))
        {
            Console.WriteLine($"      {reason}");
        }

        return 1;
    }

    private static int Balance(string[] args)
    {
        if (LoadEngine(args, out var engine) is { } failure)
        {
            return failure;
        }

        var games = IntFlag(args, "--games", 1_000);
        var seed = UlongFlag(args, "--seed", 1);
        var jobs = IntFlag(args, "--jobs", 0);
        var only = StringFlag(args, "--only");
        var outPath = StringFlag(args, "--out");

        var options = new BalanceOptions(
            Games: games,
            Seed: seed,
            OnlyMetrics: only is { } ids ? ids.Split(',').Select(s => s.Trim()).ToImmutableArray() : null,
            KeepAllRecords: HasFlag(args, "--keep-all"),
            MaxDegreeOfParallelism: jobs > 0 ? jobs : null);

        var run = BalanceLab.Run(engine!, options);
        var report = BalanceReport.Summarize(run, engine!.Definition);

        Console.Write(report.ToText(engine.Definition.Game.Id));
        Console.WriteLine($"  (mean game time {run.MeanGameMs:0.00} ms over {run.Games} game(s))");

        if (outPath is not null)
        {
            File.WriteAllText(outPath, report.ToJson());
            Console.WriteLine($"wrote JSON report to {outPath}");
        }

        // CI gate: a non-empty integrity section (any faulted or invariant-broken game) fails the run.
        return report.Integrity.IsClean ? 0 : 1;
    }

    private static int Replay(string[] args)
    {
        if (LoadEngine(args, out var engine) is { } failure)
        {
            return failure;
        }

        var recordPath = Positional(args, 2);
        if (recordPath is null)
        {
            return Usage("replay needs a record file: replay <gamePath> <recordPath>");
        }

        var record = GameJson.ReadRecord(File.ReadAllText(recordPath));
        if (!string.Equals(record.DefinitionHash, engine!.DefinitionHash, StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"warning: record was made for a different definition (record {record.DefinitionHash[..12]}…, game {engine.DefinitionHash[..12]}…)");
        }

        var result = Replayer.Replay(engine, record);
        if (result.DivergedAt is { } at)
        {
            Console.Error.WriteLine($"diverged at action {at} of {record.Actions.Length}");
            return 1;
        }

        Console.WriteLine($"replayed {record.Actions.Length} action(s); final state hash {GameJson.Hash(result.State)[..12]}…");
        return 0;
    }

    private static int Play(string[] args)
    {
        if (LoadEngine(args, out var engine) is { } failure)
        {
            return failure;
        }

        var seed = UlongFlag(args, "--seed", 1);
        var outPath = StringFlag(args, "--out");
        var setup = new GameSetup(seed, NoOptions);
        var agents = Simulator.RandomAgents(engine!, seed);

        var state = engine!.NewGame(setup);
        var actions = ImmutableArray.CreateBuilder<GameAction>();
        var cap = engine.Limits.MaxActionsPerGame;

        Console.WriteLine($"playing '{engine.Definition.Game.Id}' at seed {seed} (random agent)");
        while (state.Result is null && actions.Count < cap)
        {
            var decision = state.Decision!;
            var legal = engine.LegalActions(state);
            if (legal.IsEmpty)
            {
                Console.Error.WriteLine("dead end: no legal action");
                return 1;
            }

            var action = agents(decision.Player).Choose(engine.View(state, decision.Player), legal);
            Console.WriteLine($"  {actions.Count,3}  {engine.Describe(state, action)}");
            actions.Add(action);

            var result = engine.Apply(state, action);
            if (result.Status != ApplyStatus.Applied)
            {
                Console.Error.WriteLine($"stopped: {result.Status}");
                return 1;
            }

            state = result.State;
        }

        PrintResult(state);

        if (outPath is not null)
        {
            var record = new GameRecord(engine.DefinitionHash, setup, actions.ToImmutable(), ImmutableSortedDictionary.Create<int, string>());
            File.WriteAllText(outPath, GameJson.WriteRecord(record));
            Console.WriteLine($"wrote record to {outPath}");
        }

        return 0;
    }

    private static void PrintResult(GameState state)
    {
        if (state.Result is not { } result)
        {
            Console.WriteLine("game did not finish within the action cap");
            return;
        }

        var winners = result.Winners.IsEmpty ? "draw" : string.Join(", ", result.Winners.Select(w => w.Value));
        Console.WriteLine($"result: {winners}");
        foreach (var (seat, sheet) in result.Scores)
        {
            Console.WriteLine($"  {seat.Value}: {sheet.Total}");
        }
    }

    // ---- helpers ----------------------------------------------------------------------------

    private static int? LoadEngine(string[] args, out GameEngine? engine)
    {
        engine = null;
        if (RequirePath(args, out var path) is { } usage)
        {
            return usage;
        }

        var def = DefinitionJson.ReadDefinitionFolder(path, out var parseReport);
        if (!parseReport.IsValid)
        {
            PrintDiagnostics(parseReport);
            return 1;
        }

        var load = GameEngine.Load(def);
        if (load.Engine is null)
        {
            PrintDiagnostics(load.Report);
            return 1;
        }

        engine = load.Engine;
        return null;
    }

    private static int? RequirePath(string[] args, out string path)
    {
        path = Positional(args, 1) ?? "";
        return path.Length == 0 ? Usage($"'{args[0]}' needs a game folder path.") : null;
    }

    private static string? Positional(string[] args, int index)
    {
        var seen = 0;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--", StringComparison.Ordinal))
            {
                i++;                                        // skip the flag's value
                continue;
            }

            if (seen == index)
            {
                return args[i];
            }

            seen++;
        }

        return null;
    }

    private static string? StringFlag(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == name)
            {
                return args[i + 1];
            }
        }

        return null;
    }

    private static bool HasFlag(string[] args, string name) => Array.IndexOf(args, name) >= 0;

    private static int IntFlag(string[] args, string name, int fallback) =>
        StringFlag(args, name) is { } value ? int.Parse(value) : fallback;

    private static ulong UlongFlag(string[] args, string name, ulong fallback) =>
        StringFlag(args, name) is { } value ? ulong.Parse(value) : fallback;

    private static void PrintDiagnostics(ValidationReport report)
    {
        foreach (var d in report.Diagnostics)
        {
            Console.Error.WriteLine($"  [{d.Severity}] {d.Code} at {d.Path}: {d.Message}");
        }
    }

    private static int Usage(string? message = null)
    {
        if (message is not null)
        {
            Console.Error.WriteLine(message);
        }

        Console.Error.WriteLine("usage: tabletop <command> <gamePath> [options]");
        Console.Error.WriteLine("  validate <gamePath>");
        Console.Error.WriteLine("  simulate <gamePath> [--games N] [--seed S] [--jobs J] [--roundtrip N]");
        Console.Error.WriteLine("  balance  <gamePath> [--games N] [--seed S] [--jobs J] [--only ids] [--out report.json] [--keep-all]");
        Console.Error.WriteLine("  replay   <gamePath> <recordPath>");
        Console.Error.WriteLine("  play     <gamePath> [--seed S] [--out recordPath]");
        return 2;
    }
}
