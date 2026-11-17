using System.Collections.Immutable;
using TabletopEngine.Definitions;

namespace TabletopEngine.Core;

/// <summary>One node of a compiled effect tree. Node ids are assigned once, at load, in a fixed
/// preorder walk of every effect in the definition, so a <see cref="Frame.Node"/> stored in a
/// saved game means the same thing whenever that definition is loaded. docs/engine-design/06-core-loop.md,
/// "Node ids".</summary>
internal sealed record Node(
    int Id,
    Effect Effect,
    string Path,
    ImmutableArray<int> Children,
    bool FoldsIntoChoice);

/// <summary>The definition compiled for play: the merged entity table, the node table and the
/// lookups the machine needs. Built once by <see cref="GameLoader.Compile"/> and shared by every
/// <see cref="Machine"/> and legality query. docs/engine-design/06-core-loop.md, "The machine".</summary>
/// <remarks>Slice 4 adds merged archetypes (<see cref="Entities"/>), the named-ability and
/// procedure node maps (for <c>invoke</c>/<c>call</c>), per-node subtree sizes (for the
/// ability-re-entrancy test) and a zone index. Trigger indexing arrives with slice 7.</remarks>
internal sealed class CompiledGame
{
    public required GameDefinition Def { get; init; }
    public required string Hash { get; init; }
    public required LimitsDef Limits { get; init; }
    public required ImmutableArray<Node> Nodes { get; init; }
    public required ImmutableArray<int> SubtreeSize { get; init; }                  // node id -> node count in its subtree
    public required ImmutableSortedDictionary<string, EntityDef> Entities { get; init; }   // archetypes merged in
    public required ImmutableSortedDictionary<string, CounterDef> Counters { get; init; }
    public required ImmutableSortedDictionary<string, ZoneDef> ZonesById { get; init; }    // base zone id -> def
    public required ImmutableArray<PlayerId> Seats { get; init; }
    public required ImmutableSortedDictionary<string, int> ActionNodeById { get; init; }
    public required ImmutableSortedDictionary<string, int> AbilityNode { get; init; }      // "<defId>/<abilityName>" -> node id
    public required ImmutableSortedDictionary<string, int> ModifierOnUseNode { get; init; }   // "<defId>/<modifierId>" -> onUse node id
    public required ImmutableSortedDictionary<string, int> ProcedureNode { get; init; }    // procedure name -> node id
    public required ImmutableArray<ImmutableArray<int>> PhaseEnterNodes { get; init; }
    public required ImmutableArray<ImmutableArray<int>> PhaseExitNodes { get; init; }
    public required ImmutableArray<int> SetupStepNodes { get; init; }
    public required ImmutableSortedDictionary<string, int> PhaseIndexById { get; init; }
}

/// <summary>Merges archetypes, numbers every effect node and builds the <see cref="CompiledGame"/>.
/// The walk order is the contract in docs/engine-design/06-core-loop.md, "Node ids": actions in
/// array order; entities in id order, each ability in order; rules; procedures in name order; flow
/// phases in order, onEnter then onExit; setup steps.</summary>
internal static class GameLoader
{
    private sealed class NodeBuilder
    {
        public int Id;
        public required Effect Effect;
        public required string Path;
        public ImmutableArray<int> Children = ImmutableArray<int>.Empty;
    }

    public static CompiledGame Compile(GameDefinition def, EngineOptions? options)
    {
        // The definition loader (ArchetypeMerge.Apply) already merged archetypes into def.Entities,
        // keeping Extends only as vestigial provenance; use the merged entities as-is.
        var entities = def.Entities;

        var builders = new List<NodeBuilder>();
        var abilityNode = ImmutableSortedDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
        var modifierOnUse = ImmutableSortedDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
        var procedureNode = ImmutableSortedDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);

        int Number(Effect effect, string path)
        {
            var nb = new NodeBuilder { Effect = effect, Path = path };
            nb.Id = builders.Count;
            builders.Add(nb);                       // reserve this id before descending: preorder

            var children = new List<int>();
            switch (effect)
            {
                case Seq s:
                    for (var i = 0; i < s.Steps.Length; i++)
                    {
                        children.Add(Number(s.Steps[i], $"{path}/steps/{i}"));
                    }

                    break;
                case If ifEffect:
                    children.Add(Number(ifEffect.Then, $"{path}/then"));
                    if (ifEffect.Else is { } elseEffect)
                    {
                        children.Add(Number(elseEffect, $"{path}/else"));
                    }

                    break;
                case May may:
                    children.Add(Number(may.Effect, $"{path}/effect"));
                    break;
                case ForEach forEach:
                    children.Add(Number(forEach.Effect, $"{path}/effect"));
                    break;
                case Repeat repeat:
                    children.Add(Number(repeat.Effect, $"{path}/effect"));
                    break;
                case ChooseBranch chooseBranch:
                    for (var i = 0; i < chooseBranch.Options.Length; i++)
                    {
                        children.Add(Number(chooseBranch.Options[i].Effect, $"{path}/options/{i}/effect"));
                    }

                    break;
            }

            nb.Children = [..children];
            return nb.Id;
        }

        // 1. actions, in array order.
        var actionNodeById = ImmutableSortedDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < def.Actions.Length; i++)
        {
            actionNodeById[def.Actions[i].Id] = Number(def.Actions[i].Effect, $"actions/{i}/effect");
        }

        // 2. entities (merged), in id order, each ability in order.
        foreach (var (id, entity) in entities)
        {
            for (var j = 0; j < entity.Abilities.Length; j++)
            {
                var abilityPath = $"entities/{id}/abilities/{j}";
                switch (entity.Abilities[j])
                {
                    case NamedAbility named:
                        abilityNode[$"{id}/{named.Name}"] = Number(named.Effect, $"{abilityPath}/effect");
                        break;
                    case TriggerAbility trigger:
                        Number(trigger.Effect, $"{abilityPath}/effect");
                        break;
                    case ActionAbility action:
                        Number(action.Action.Effect, $"{abilityPath}/action/effect");
                        break;
                    case CostModifierAbility cm when cm.OnUse is { } onUse:
                        modifierOnUse[$"{id}/{cm.Id}"] = Number(onUse, $"{abilityPath}/onUse");
                        break;
                }
            }
        }

        // 3. rules, in array order.
        for (var i = 0; i < def.Rules.Length; i++)
        {
            Number(def.Rules[i].Effect, $"rules/{i}/effect");
        }

        // 4. procedures, in name order (sorted dictionary).
        foreach (var (name, proc) in def.Procedures)
        {
            procedureNode[name] = Number(proc.Effect, $"procedures/{name}/effect");
        }

        // 5. flow phases, in order: onEnter then onExit.
        var phaseEnter = ImmutableArray.CreateBuilder<ImmutableArray<int>>();
        var phaseExit = ImmutableArray.CreateBuilder<ImmutableArray<int>>();
        var phaseIndex = ImmutableSortedDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < def.Flow.Phases.Length; i++)
        {
            var phase = def.Flow.Phases[i];
            phaseIndex[phase.Id] = i;

            var enter = ImmutableArray.CreateBuilder<int>();
            for (var j = 0; j < phase.OnEnter.Length; j++)
            {
                enter.Add(Number(phase.OnEnter[j], $"flow/phases/{i}/onEnter/{j}"));
            }

            phaseEnter.Add(enter.ToImmutable());

            var exit = ImmutableArray.CreateBuilder<int>();
            for (var j = 0; j < phase.OnExit.Length; j++)
            {
                exit.Add(Number(phase.OnExit[j], $"flow/phases/{i}/onExit/{j}"));
            }

            phaseExit.Add(exit.ToImmutable());
        }

        // 6. setup steps.
        var setupNodes = ImmutableArray.CreateBuilder<int>();
        for (var j = 0; j < def.Setup.Steps.Length; j++)
        {
            setupNodes.Add(Number(def.Setup.Steps[j], $"setup/steps/{j}"));
        }

        var nodes = builders
            .Select(b => new Node(b.Id, b.Effect, b.Path, b.Children, Folds(b.Effect, def)))
            .ToImmutableArray();

        // Subtree sizes: children always have higher ids (preorder), so one pass from the last node up.
        var subtree = new int[nodes.Length];
        for (var i = nodes.Length - 1; i >= 0; i--)
        {
            var size = 1;
            foreach (var child in nodes[i].Children)
            {
                size += subtree[child];
            }

            subtree[i] = size;
        }

        var counters = ImmutableSortedDictionary.CreateBuilder<string, CounterDef>(StringComparer.Ordinal);
        foreach (var counter in def.Counters)
        {
            counters[counter.Id] = counter;
        }

        var zonesById = ImmutableSortedDictionary.CreateBuilder<string, ZoneDef>(StringComparer.Ordinal);
        foreach (var zone in def.Zones)
        {
            zonesById[zone.Id] = zone;
        }

        return new CompiledGame
        {
            Def = def,
            Hash = DefinitionJson.HashDefinition(def),
            Limits = options?.Limits ?? def.Limits,
            Nodes = nodes,
            SubtreeSize = [..subtree],
            Entities = entities,
            Counters = counters.ToImmutable(),
            ZonesById = zonesById.ToImmutable(),
            Seats = def.Game.Seats.Select(s => new PlayerId(s)).ToImmutableArray(),
            ActionNodeById = actionNodeById.ToImmutable(),
            AbilityNode = abilityNode.ToImmutable(),
            ModifierOnUseNode = modifierOnUse.ToImmutable(),
            ProcedureNode = procedureNode.ToImmutable(),
            PhaseEnterNodes = phaseEnter.ToImmutable(),
            PhaseExitNodes = phaseExit.ToImmutable(),
            SetupStepNodes = setupNodes.ToImmutable(),
            PhaseIndexById = phaseIndex.ToImmutable(),
        };
    }

    /// <summary>Whether a <c>may</c> or a <c>repeat</c>-with-<c>max</c> folds its skip into the first
    /// choice it reaches instead of asking separately. The walk follows the first step of a <c>seq</c>,
    /// a <c>call</c> into its procedure, and a nested <c>may</c> / <c>repeat</c>-with-<c>max</c>, and
    /// folds when it lands on a choice op or a <c>pay</c>. docs/engine-design/06-core-loop.md,
    /// "Folding".</summary>
    private static bool Folds(Effect effect, GameDefinition def) => effect switch
    {
        May may => FirstIsChoiceOrPay(may.Effect, def, []),
        Repeat { Max: not null } repeat => FirstIsChoiceOrPay(repeat.Effect, def, []),
        _ => false,
    };

    private static bool FirstIsChoiceOrPay(Effect effect, GameDefinition def, List<string> visitingProcedures) => effect switch
    {
        ChooseEntity or ChooseCounter or ChooseNumber or ChooseBranch or Pay => true,
        Seq s => s.Steps.Length > 0 && FirstIsChoiceOrPay(s.Steps[0], def, visitingProcedures),
        May may => FirstIsChoiceOrPay(may.Effect, def, visitingProcedures),
        Repeat { Max: not null } repeat => FirstIsChoiceOrPay(repeat.Effect, def, visitingProcedures),
        Call call => FollowCall(call, def, visitingProcedures),
        _ => false,
    };

    private static bool FollowCall(Call call, GameDefinition def, List<string> visitingProcedures)
    {
        if (visitingProcedures.Contains(call.Procedure) || !def.Procedures.TryGetValue(call.Procedure, out var proc))
        {
            return false;                                    // a cycle (validation rejects these) or an unknown procedure
        }

        visitingProcedures.Add(call.Procedure);
        var folds = FirstIsChoiceOrPay(proc.Effect, def, visitingProcedures);
        visitingProcedures.RemoveAt(visitingProcedures.Count - 1);
        return folds;
    }
}
