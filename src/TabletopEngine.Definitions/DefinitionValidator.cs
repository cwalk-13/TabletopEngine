using System.Collections.Immutable;

namespace TabletopEngine.Definitions;

/// <summary>Walks an Effect tree, visiting every node (including itself) with its path, so
/// callers can check reference fields such as Call.Procedure or Emit.Event without re-deriving
/// the walk themselves.</summary>
internal static class EffectWalk
{
    public static void Walk(Effect effect, string path, Action<Effect, string> visit)
    {
        visit(effect, path);
        switch (effect)
        {
            case Seq s:
                for (var i = 0; i < s.Steps.Length; i++)
                {
                    Walk(s.Steps[i], $"{path}/steps/{i}", visit);
                }

                break;
            case If ifEffect:
                Walk(ifEffect.Then, $"{path}/then", visit);
                if (ifEffect.Else is { } elseEffect)
                {
                    Walk(elseEffect, $"{path}/else", visit);
                }

                break;
            case May may:
                Walk(may.Effect, $"{path}/effect", visit);
                break;
            case ForEach forEach:
                Walk(forEach.Effect, $"{path}/effect", visit);
                break;
            case Repeat repeat:
                Walk(repeat.Effect, $"{path}/effect", visit);
                break;
            case ChooseBranch chooseBranch:
                for (var i = 0; i < chooseBranch.Options.Length; i++)
                {
                    Walk(chooseBranch.Options[i].Effect, $"{path}/options/{i}/effect", visit);
                }

                break;
        }
    }
}

/// <summary>Walks an Expr tree, visiting every node with its path (mirroring the path scheme
/// ExprJson.ReadExpr builds, so a diagnostic lands where the sub-expression was read). Only the
/// two Expr-bearing shapes recurse: an ArithExpr's args and a SumExpr's <c>each</c>.</summary>
internal static class ExprWalk
{
    public static void Walk(Expr expr, string path, Action<Expr, string> visit)
    {
        visit(expr, path);
        switch (expr)
        {
            case ArithExpr arith:
                var key = ArithKey(arith.Op);
                for (var i = 0; i < arith.Args.Length; i++)
                {
                    Walk(arith.Args[i], $"{path}/{key}/{i}", visit);
                }

                break;
            case SumExpr sum:
                Walk(sum.Each, $"{path}/each", visit);
                break;
        }
    }

    private static string ArithKey(ArithOp op) => op switch
    {
        ArithOp.Add => "add",
        ArithOp.Sub => "sub",
        ArithOp.Mul => "mul",
        ArithOp.Div => "div",
        ArithOp.Min => "min",
        ArithOp.Max => "max",
        _ => "?",
    };
}

/// <summary>Checks a definition for coherence without running a game: a definition that does
/// not validate cannot be loaded. docs/engine-design/01-design.md, Static validation. This
/// covers Identity, Numbers, Flow, Procedures, a representative slice of References and the
/// balance-metric declarations; Scope, Deck math and Likely-typos are not yet implemented — see
/// the build log.</summary>
public static class DefinitionValidator
{
    private static readonly ImmutableArray<string> EngineEvents =
    [
        "counterChanged", "entityMoved", "entityAttached", "abilityInvoked", "zoneShuffled",
        "revealed", "rolled", "actionTaken", "turnBegan", "turnEnded", "phaseBegan", "phaseEnded",
        "gameStarted", "gameEnded", "choiceForced", "fizzled",
    ];

    public static ValidationReport Validate(GameDefinition def)
    {
        var diagnostics = new List<Diagnostic>();
        void Error(string code, string path, string message) => diagnostics.Add(new Diagnostic(Severity.Error, code, message, path));

        CheckDuplicateIds(def, Error);
        CheckCounters(def, Error);
        CheckCounterGroups(def, Error);
        CheckFlow(def, Error);
        CheckProcedureRecursion(def, Error);
        CheckEffectReferences(def, Error);
        CheckMetrics(def, Error);

        return new ValidationReport([..diagnostics]);
    }

    private static void CheckDuplicateIds(GameDefinition def, Action<string, string, string> error)
    {
        CheckDuplicates(def.Counters.Select(c => c.Id), "counters", error);
        CheckDuplicates(def.Zones.Select(z => z.Id), "zones", error);
        CheckDuplicates(def.Actions.Select(a => a.Id), "actions", error);
    }

    private static void CheckDuplicates(IEnumerable<string> ids, string section, Action<string, string, string> error)
    {
        var seen = new List<string>();
        foreach (var id in ids)
        {
            if (seen.Contains(id))
            {
                error("identity.duplicateId", $"{section}/{id}", $"'{id}' is defined more than once in '{section}'.");
            }
            else
            {
                seen.Add(id);
            }
        }
    }

    private static void CheckCounters(GameDefinition def, Action<string, string, string> error)
    {
        foreach (var c in def.Counters)
        {
            var path = $"counters/{c.Id}";
            if (c.Max is { } max && c.Min > max)
            {
                error("numbers.minAboveMax", path, $"Counter '{c.Id}' has min {c.Min} above max {max}.");
            }

            if (c.Start < c.Min || (c.Max is { } maxForStart && c.Start > maxForStart))
            {
                error("numbers.startOutOfBounds", path, $"Counter '{c.Id}' has a start value of {c.Start}, outside [{c.Min}, {(c.Max is { } m ? m.ToString() : "")}].");
            }
        }
    }

    private static void CheckCounterGroups(GameDefinition def, Action<string, string, string> error)
    {
        var counterIds = def.Counters.Select(c => c.Id).ToImmutableArray();
        foreach (var (group, ids) in def.CounterGroups)
        {
            for (var i = 0; i < ids.Length; i++)
            {
                if (!counterIds.Contains(ids[i]))
                {
                    error("references.unknownCounter", $"counterGroups/{group}/{i}", $"Counter group '{group}' names '{ids[i]}', which is not a declared counter.");
                }
            }
        }
    }

    private static void CheckFlow(GameDefinition def, Action<string, string, string> error)
    {
        var phaseIds = def.Flow.Phases.Select(p => p.Id).ToImmutableArray();
        if (def.Flow.Start.Length > 0 && !phaseIds.Contains(def.Flow.Start))
        {
            error("flow.missingStartPhase", "flow/start", $"Flow starts at '{def.Flow.Start}', which is not a declared phase.");
        }

        for (var i = 0; i < def.Flow.Phases.Length; i++)
        {
            var phase = def.Flow.Phases[i];
            if (phase.Next is { } next && !phaseIds.Contains(next))
            {
                error("flow.nextGoesNowhere", $"flow/phases/{i}/next", $"Phase '{phase.Id}' continues to '{next}', which is not a declared phase.");
            }
        }
    }

    private static void CheckProcedureRecursion(GameDefinition def, Action<string, string, string> error)
    {
        var visiting = new List<string>();
        var cleared = new List<string>();

        void Visit(string name, string path)
        {
            if (cleared.Contains(name) || !def.Procedures.ContainsKey(name))
            {
                return;
            }

            if (visiting.Contains(name))
            {
                error("procedures.recursion", path, $"Procedure '{name}' calls itself, directly or through others.");
                return;
            }

            visiting.Add(name);
            EffectWalk.Walk(def.Procedures[name].Effect, path, (node, nodePath) =>
            {
                if (node is Call call)
                {
                    Visit(call.Procedure, nodePath);
                }
            });
            visiting.RemoveAt(visiting.Count - 1);
            cleared.Add(name);
        }

        foreach (var name in def.Procedures.Keys)
        {
            Visit(name, $"procedures/{name}/effect");
        }
    }

    private static void CheckEffectReferences(GameDefinition def, Action<string, string, string> error)
    {
        void CheckEffect(Effect root, string path) => EffectWalk.Walk(root, path, (node, nodePath) =>
        {
            switch (node)
            {
                case Call call when !def.Procedures.ContainsKey(call.Procedure):
                    error("references.unknownProcedure", nodePath, $"'{call.Procedure}' is not a declared procedure.");
                    break;
                case Emit emit when !def.Events.ContainsKey(emit.Event):
                    error("references.unknownEvent", nodePath, $"'{emit.Event}' is not a declared event.");
                    break;
            }
        });

        void CheckOn(string on, string path)
        {
            if (!EngineEvents.Contains(on) && !def.Events.ContainsKey(on))
            {
                error("references.undeclaredTriggerEvent", path, $"Trigger listens for '{on}', which is neither an engine event nor a declared game event.");
            }
        }

        foreach (var (id, entity) in def.Entities)
        {
            for (var i = 0; i < entity.Abilities.Length; i++)
            {
                var abilityPath = $"entities/{id}/abilities/{i}";
                switch (entity.Abilities[i])
                {
                    case NamedAbility named:
                        CheckEffect(named.Effect, $"{abilityPath}/effect");
                        break;
                    case TriggerAbility trigger:
                        CheckOn(trigger.On, $"{abilityPath}/on");
                        CheckEffect(trigger.Effect, $"{abilityPath}/effect");
                        break;
                    case CostModifierAbility modifier when modifier.OnUse is { } onUse:
                        CheckEffect(onUse, $"{abilityPath}/onUse");
                        break;
                    case ActionAbility action:
                        CheckEffect(action.Action.Effect, $"{abilityPath}/action/effect");
                        break;
                }
            }
        }

        for (var i = 0; i < def.Actions.Length; i++)
        {
            CheckEffect(def.Actions[i].Effect, $"actions/{i}/effect");
        }

        foreach (var (id, proc) in def.Procedures)
        {
            CheckEffect(proc.Effect, $"procedures/{id}/effect");
        }

        for (var i = 0; i < def.Flow.Phases.Length; i++)
        {
            var phase = def.Flow.Phases[i];
            for (var j = 0; j < phase.OnEnter.Length; j++)
            {
                CheckEffect(phase.OnEnter[j], $"flow/phases/{i}/onEnter/{j}");
            }

            for (var j = 0; j < phase.OnExit.Length; j++)
            {
                CheckEffect(phase.OnExit[j], $"flow/phases/{i}/onExit/{j}");
            }
        }

        for (var i = 0; i < def.Setup.Steps.Length; i++)
        {
            CheckEffect(def.Setup.Steps[i], $"setup/steps/{i}");
        }

        for (var i = 0; i < def.Rules.Length; i++)
        {
            CheckOn(def.Rules[i].On, $"rules/{i}/on");
            CheckEffect(def.Rules[i].Effect, $"rules/{i}/effect");
        }
    }

    /// <summary>Reference and payload-scope checks for the declared balance metrics
    /// (docs/engine-design/08-simulation-and-balance.md, "Declaring game-specific metrics"): an
    /// <c>event</c> metric's <c>on</c> must be an engine or declared event and each <c>where</c> field
    /// must exist on a declared event's payload; a <c>tally</c>/<c>gauge</c> metric's <c>value</c> may
    /// reference only counters and counter groups that exist — the same reference checks cards get.
    /// The deeper scope rules the spec names (no <c>$this</c>; <c>$you</c> only with <c>per: seat</c>)
    /// are bound when the collectors are built (slice 14) and are not enforced here — see the build
    /// log.</summary>
    private static void CheckMetrics(GameDefinition def, Action<string, string, string> error)
    {
        var counterIds = def.Counters.Select(c => c.Id).ToImmutableArray();
        var metrics = def.Checks.Metrics;
        for (var i = 0; i < metrics.Length; i++)
        {
            var m = metrics[i];
            var path = $"checks/metrics/{i}";

            if (m.Kind == MetricKind.Event)
            {
                if (m.On is not { } on)
                {
                    continue;
                }

                if (!EngineEvents.Contains(on) && !def.Events.ContainsKey(on))
                {
                    error("references.undeclaredMetricEvent", $"{path}/on", $"Metric '{m.Id}' counts '{on}', which is neither an engine event nor a declared game event.");
                }
                else if (def.Events.TryGetValue(on, out var ev) && m.Where is { } where)
                {
                    foreach (var (field, _) in where.Fields)
                    {
                        if (!ev.Fields.ContainsKey(field))
                        {
                            error("references.unknownEventField", $"{path}/where/{field}", $"Metric '{m.Id}' filters on field '{field}', which event '{on}' does not declare.");
                        }
                    }
                }

                continue;
            }

            if (m.Value is not { } value)
            {
                continue;
            }

            ExprWalk.Walk(value, $"{path}/value", (node, nodePath) =>
            {
                switch (node)
                {
                    case CounterExpr counter when !counterIds.Contains(counter.Counter):
                        error("references.unknownCounter", $"{nodePath}/counter", $"Metric '{m.Id}' reads counter '{counter.Counter}', which is not a declared counter.");
                        break;
                    case CounterSumExpr counterSum when !def.CounterGroups.ContainsKey(counterSum.Group):
                        error("references.unknownCounterGroup", $"{nodePath}/counterSum", $"Metric '{m.Id}' reads counter group '{counterSum.Group}', which is not a declared counter group.");
                        break;
                    case CounterTypesExpr counterTypes when !def.CounterGroups.ContainsKey(counterTypes.Group):
                        error("references.unknownCounterGroup", $"{nodePath}/counterTypes", $"Metric '{m.Id}' reads counter group '{counterTypes.Group}', which is not a declared counter group.");
                        break;
                }
            });
        }
    }
}
