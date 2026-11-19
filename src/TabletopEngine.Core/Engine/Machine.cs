using System.Collections.Immutable;
using System.Globalization;
using TabletopEngine.Definitions;

namespace TabletopEngine.Core;

/// <summary>The four outcomes of stepping a frame. docs/engine-design/06-core-loop.md, "The
/// machine". <c>Push</c> and <c>Ask</c> carry the updated self-frame the pseudocode replaces the
/// top with; <c>Done</c> likewise carries the final frame whose Vars are handed back, so a handler
/// that binds a name does it by returning that frame.</summary>
internal abstract record Step;

internal sealed record Done(Frame Self) : Step;

internal sealed record Push(Frame Self, Frame Child) : Step;

internal sealed record Ask(Frame Self, Decision Decision) : Step;

internal sealed record Fail : Step;

internal enum AdvanceResult { Continue, Stop }

/// <summary>Built around one state, run, then discarded: the interpreter that <c>Apply</c> and
/// <c>NewGame</c> drive. The working state is replaced, never edited in place.
/// docs/engine-design/06-core-loop.md.</summary>
/// <remarks>Slice 3 implements seq, if, let, chooseNumber, gain, lose, set and transfer; flow
/// (<c>Advance</c>, <c>EndGame</c>, <c>NewGame</c>); and the Run/Unwind loop. Trigger matching in
/// <see cref="Emit"/> is a no-op until slice 7 — slice-3 fixtures declare no triggers, so no event
/// has a candidate — and the remaining ops throw until their slices.</remarks>
internal sealed class Machine
{
    private static readonly HolderRef SelfHolder = new("$you", null, null);

    private readonly CompiledGame _game;
    private GameState _state;
    private readonly List<GameEvent> _events = [];
    private int _steps;
    private int _triggersRun;
    private Fault? _fault;                          // set by a handler (settle) that must fault the whole action
    private readonly RunTrace? _trace;             // slice 9: opt-in fuzz instrumentation (node coverage + step/trigger maxima); null = off

    private Machine(CompiledGame game, GameState state, RunTrace? trace = null)
    {
        _game = game;
        _state = state;
        _trace = trace;
    }

    // ---- Public entry points -------------------------------------------------------------

    public static ApplyResult Apply(CompiledGame game, GameState input, GameAction action, RunTrace? trace = null)
    {
        var legal = Legal.Check(game, input, action);
        if (!legal.IsLegal)
        {
            // The input state is returned untouched, by reference: "Apply never returns a half-run state."
            return new ApplyResult(ApplyStatus.Rejected, input, ImmutableArray<GameEvent>.Empty, legal.Rejection, null);
        }

        var m = new Machine(game, input, trace);
        var hidden = HiddenArgs(game, input, action);

        if (action.Type == "choose")
        {
            m.DeliverPick(action.Args["pick"]);
        }
        else
        {
            var found = Legal.FindAction(game, input, action.Type, action.Actor)
                ?? throw new InvalidOperationException("CheckLegal accepted an action that FindAction cannot locate.");
            m.EmitActionTaken(action.Actor, action.Type);
            var node = found.Carrier is { } carrierId
                ? game.GrantedActionNode[$"{input.Entities[carrierId].Def}/{found.Def.Id}"]
                : game.ActionNodeById[found.Def.Id];
            var root = found.Def.Slot == ActionSlot.Main ? RootKind.MainAction : RootKind.FreeAction;
            m.PushRoot(node, root, action.Actor, found.Carrier, ArgsToVars(action.Args));
            m._state = m._state with { Decision = null };
        }

        var fault = m.Run();
        if (m._trace is { } ran)
        {
            ran.MaxSteps = Math.Max(ran.MaxSteps, m._steps);
            ran.MaxTriggers = Math.Max(ran.MaxTriggers, m._triggersRun);
        }

        if (fault is not null)
        {
            return new ApplyResult(ApplyStatus.Faulted, input, ImmutableArray<GameEvent>.Empty, null, fault);
        }

        var final = m._state with
        {
            Seq = input.Seq + 1,
            Log = input.Log.Add(new LoggedAction(action, hidden)),
        };
        return new ApplyResult(ApplyStatus.Applied, final, [.. m._events], null, null);
    }

    public static GameState NewGame(CompiledGame game, GameSetup setup, RunTrace? trace = null)
    {
        var def = game.Def;

        var players = ImmutableSortedDictionary.CreateBuilder<PlayerId, PlayerState>(Comparer<PlayerId>.Default);
        foreach (var seat in game.Seats)
        {
            var counters = ImmutableSortedDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
            foreach (var counter in def.Counters)
            {
                if (counter.Scope.Contains(CounterScope.Player))
                {
                    counters[counter.Id] = counter.Start;
                }
            }

            players[seat] = new PlayerState(counters.ToImmutable());
        }

        var globals = ImmutableSortedDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
        foreach (var counter in def.Counters)
        {
            if (counter.Scope.Contains(CounterScope.Game))
            {
                globals[counter.Id] = counter.Start;
            }
        }

        var zones = ImmutableSortedDictionary.CreateBuilder<ZoneId, ImmutableList<EntityId?>>(Comparer<ZoneId>.Default);
        foreach (var zone in def.Zones)
        {
            if (zone.Per == ZoneOwnership.Player)
            {
                foreach (var seat in game.Seats)
                {
                    zones[new ZoneId($"{zone.Id}:{seat.Value}")] = InitZone(zone);
                }
            }
            else
            {
                zones[new ZoneId(zone.Id)] = InitZone(zone);
            }
        }

        var entities = InstantiateComponents(game, zones);
        var flow = new FlowState(def.Flow.Start, FlowStage.Entering, 0, 0, null, false, false, 0);

        var state = new GameState(
            DefinitionHash: game.Hash,
            Setup: setup,
            Seq: 0,
            Rng: Pcg32.Seed(setup.Seed, 54),
            Flow: flow,
            Players: players.ToImmutable(),
            Globals: globals.ToImmutable(),
            Entities: entities,
            Zones: zones.ToImmutable(),
            Stack: ImmutableList<Frame>.Empty,
            Triggers: ImmutableList<PendingTrigger>.Empty,
            Decision: null,
            Result: null,
            Log: ImmutableList<LoggedAction>.Empty);

        var m = new Machine(game, state, trace);
        m.Emit("gameStarted");
        m.PushSystemEffects(game.SetupStepNodes);
        m.Drain();
        m.EnterPhase(def.Flow.Start);
        var fault = m.Run();
        if (fault is not null)
        {
            throw new EngineFaultException(fault);
        }

        return m._state;
    }

    private static ImmutableList<EntityId?> InitZone(ZoneDef zone) =>
        zone is { Layout: ZoneLayout.Slots, Slots: { } count }
            ? ImmutableList.CreateRange(Enumerable.Repeat<EntityId?>(null, count))
            : ImmutableList<EntityId?>.Empty;

    private static readonly ImmutableSortedDictionary<string, int> EmptyCounters =
        ImmutableSortedDictionary.Create<string, int>(StringComparer.Ordinal);

    /// <summary>Creates the setup components as entities, ids 1..N in component order, inserting each
    /// into its zone and mutating the zone builder in place. docs/engine-design/06-core-loop.md,
    /// <c>NewGame</c>.</summary>
    private static ImmutableSortedDictionary<EntityId, Entity> InstantiateComponents(
        CompiledGame game,
        ImmutableSortedDictionary<ZoneId, ImmutableList<EntityId?>>.Builder zones)
    {
        var entities = ImmutableSortedDictionary.CreateBuilder<EntityId, Entity>(Comparer<EntityId>.Default);
        var nextId = 1;

        foreach (var component in game.Def.Setup.Components)
        {
            foreach (var defId in ComponentDefinitions(game, component))
            {
                for (var copy = 0; copy < component.Count; copy++)
                {
                    if (component.PerSeat)
                    {
                        foreach (var seat in game.Seats)
                        {
                            nextId = CreateEntity(game, entities, zones, nextId, defId, $"{component.Zone}:{seat.Value}");
                        }
                    }
                    else
                    {
                        nextId = CreateEntity(game, entities, zones, nextId, defId, component.Zone);
                    }
                }
            }
        }

        return entities.ToImmutable();
    }

    private static IEnumerable<string> ComponentDefinitions(CompiledGame game, ComponentDef component)
    {
        if (component.Def is { } defId)
        {
            return [defId];
        }

        if (component.Kind is { } kind)
        {
            return game.Entities
                .Where(pair => pair.Value.Kind == kind && MatchesWhere(pair.Value, component.Where))
                .Select(pair => pair.Key);
        }

        return [];
    }

    private static bool MatchesWhere(EntityDef entity, ImmutableSortedDictionary<string, PropValue>? where)
    {
        if (where is null)
        {
            return true;
        }

        foreach (var (prop, value) in where)
        {
            if (!entity.Props.TryGetValue(prop, out var actual) || !actual.Equals(value))
            {
                return false;
            }
        }

        return true;
    }

    private static int CreateEntity(
        CompiledGame game,
        ImmutableSortedDictionary<EntityId, Entity>.Builder entities,
        ImmutableSortedDictionary<ZoneId, ImmutableList<EntityId?>>.Builder zones,
        int id,
        string defId,
        string zoneText)
    {
        var zone = new ZoneId(zoneText);
        var owner = OwnerOf(game, zone);
        var zoneDef = ZoneDefForConcrete(game, zone);
        var entityId = new EntityId(id);
        var list = zones.TryGetValue(zone, out var existing) ? existing : ImmutableList<EntityId?>.Empty;

        int? slot = null;
        if (zoneDef is { Layout: ZoneLayout.Slots })
        {
            var empty = LowestEmptySlot(list);
            if (empty is { } index)
            {
                slot = index;
                list = list.SetItem(index, entityId);
            }
            else
            {
                slot = list.Count;
                list = list.Add(entityId);
            }
        }
        else
        {
            list = list.Add(entityId);
        }

        zones[zone] = list;
        entities[entityId] = new Entity(entityId, defId, owner, zone, slot, null, EmptyCounters);
        return id + 1;
    }

    private static PlayerId? OwnerOf(CompiledGame game, ZoneId zone)
    {
        var (baseId, suffix) = SplitZone(zone.Value);
        return suffix is { } seat && game.ZonesById.TryGetValue(baseId, out var def) && def.Per == ZoneOwnership.Player
            ? new PlayerId(seat)
            : null;
    }

    private static ZoneDef? ZoneDefForConcrete(CompiledGame game, ZoneId zone) =>
        game.ZonesById.TryGetValue(SplitZone(zone.Value).BaseId, out var def) ? def : null;

    private static int? LowestEmptySlot(ImmutableList<EntityId?> list)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i] is null)
            {
                return i;
            }
        }

        return null;
    }

    private static (string BaseId, string? Suffix) SplitZone(string zone)
    {
        var colon = zone.IndexOf(':', StringComparison.Ordinal);
        return colon < 0 ? (zone, null) : (zone[..colon], zone[(colon + 1)..]);
    }

    private static ImmutableSortedDictionary<string, Value> ArgsToVars(ImmutableSortedDictionary<string, string> args)
    {
        var vars = ImmutableSortedDictionary.CreateBuilder<string, Value>(StringComparer.Ordinal);
        foreach (var (name, text) in args)
        {
            var id = EntityIdFormat.Parse(text);   // every action parameter binds one entity
            vars[name] = new Value(ValueKind.Entities, 0, null, [id], null);
        }

        return vars.ToImmutable();
    }

    private static ImmutableArray<string> HiddenArgs(CompiledGame game, GameState state, GameAction action)
    {
        var hidden = ImmutableArray.CreateBuilder<string>();
        foreach (var (name, text) in action.Args)
        {
            if (EntityIdFormat.TryParse(text, out var id) &&
                state.Entities.TryGetValue(id, out var entity) &&
                !IsZonePublic(game, entity.Zone))
            {
                hidden.Add(name);
            }
        }

        return hidden.ToImmutable();
    }

    private static bool IsZonePublic(CompiledGame game, ZoneId zone)
    {
        var baseId = zone.Value;
        var colon = baseId.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0)
        {
            baseId = baseId[..colon];
        }

        foreach (var def in game.Def.Zones)
        {
            if (def.Id == baseId)
            {
                return def.Visibility == Visibility.Public;
            }
        }

        return true;   // an unknown zone does not redact; full visibility rules land with Views (slice 8)
    }

    // ---- The Run loop --------------------------------------------------------------------

    private Fault? Run()
    {
        while (true)
        {
            if (_fault is not null)
            {
                return _fault;                         // a handler (settle) exceeded a limit; the working state is dropped
            }

            _steps++;
            if (_steps > _game.Limits.MaxStepsPerAction)
            {
                return new Fault(FaultCode.StepLimit, $"An action exceeded {_game.Limits.MaxStepsPerAction} steps.", TopNode());
            }

            if (_state.Stack.Count > _game.Limits.MaxStackDepth)
            {
                return new Fault(FaultCode.DepthLimit, $"The stack exceeded depth {_game.Limits.MaxStackDepth}.", TopNode());
            }

            if (_state.Result is not null)
            {
                return null;
            }

            if (_state.Stack.Count > 0)
            {
                switch (StepTop())
                {
                    case Done done:
                        SetTop(done.Self);
                        PopAndHandBack();
                        break;
                    case Push push:
                        SetTop(push.Self);
                        PushFrame(push.Child);
                        break;
                    case Ask ask:
                        SetTop(ask.Self);
                        _state = _state with { Decision = ask.Decision };
                        return null;
                    case Fail:
                        Unwind();
                        break;
                    default:
                        throw new NotSupportedException("Unknown step outcome.");
                }

                continue;
            }

            if (_state.Triggers.Count > 0)
            {
                _triggersRun++;
                if (_triggersRun > _game.Limits.MaxTriggersPerAction)
                {
                    return new Fault(FaultCode.TriggerLimit, $"An action queued more than {_game.Limits.MaxTriggersPerAction} triggers.", null);
                }

                var trigger = _state.Triggers[0];
                _state = _state with { Triggers = _state.Triggers.RemoveAt(0) };
                PushRoot(trigger.Node, RootKind.Trigger, trigger.Controller, trigger.Source, EventVars(trigger.Event));
                continue;
            }

            if (AnyEndWhenHolds())
            {
                EndGame();
                return null;
            }

            if (Advance() == AdvanceResult.Stop)
            {
                return null;
            }
        }
    }

    private int? TopNode() => _state.Stack.Count > 0 ? _state.Stack[^1].Node : null;

    private static ImmutableSortedDictionary<string, Value> EventVars(GameEvent e)
    {
        // Trigger frames see one "event.<field>" binding per payload field (slice 7 resolves them).
        var vars = ImmutableSortedDictionary.CreateBuilder<string, Value>(StringComparer.Ordinal);
        foreach (var (field, value) in e.Fields)
        {
            vars[$"event.{field}"] = value;
        }

        return vars.ToImmutable();
    }

    // ---- Stack mechanics -----------------------------------------------------------------

    private Frame Top => _state.Stack[^1];

    private void SetTop(Frame frame) => _state = _state with { Stack = _state.Stack.SetItem(_state.Stack.Count - 1, frame) };

    private void PushFrame(Frame frame) => _state = _state with { Stack = _state.Stack.Add(frame) };

    private Frame PopFrame()
    {
        var frame = Top;
        _state = _state with { Stack = _state.Stack.RemoveAt(_state.Stack.Count - 1) };
        return frame;
    }

    private void PushRoot(int node, RootKind root, PlayerId? you, EntityId? self, ImmutableSortedDictionary<string, Value> vars) =>
        PushFrame(new Frame(node, 0, root, you, self, vars, ImmutableList<string>.Empty, false));

    private static Frame Child(Frame parent, int node, bool skippable = false) =>
        new(node, 0, null, parent.You, parent.This, parent.Vars, ImmutableList<string>.Empty, skippable);

    private void PopAndHandBack()
    {
        var frame = PopFrame();
        if (frame.Root is { } root)
        {
            if (root == RootKind.MainAction)
            {
                MarkMainActionDone();
            }

            return;                                      // a root has no parent
        }

        var parent = Top;
        if (_game.Nodes[parent.Node].Effect is Call or Invoke or Pay)
        {
            // Fresh scope: nothing is handed back. A pay's only children are modifier onUse effects,
            // which run in their own scope ($this = carrier, $you = payer, $card) and must not leak
            // their bindings into the pay frame or the enclosing sequence.
            return;
        }

        SetTop(parent with { Vars = frame.Vars });
    }

    private void Unwind()
    {
        while (true)
        {
            var frame = PopFrame();                       // its Vars are dropped
            if (frame.Root is { } root)
            {
                if (root == RootKind.MainAction)
                {
                    MarkMainActionDone();
                }

                return;
            }

            var op = _game.Nodes[Top.Node].Effect;
            if (op is May or Repeat or Invoke)
            {
                // The may / loop / ability is over. A main-action root in this slot still records done.
                var popped = PopFrame();
                if (popped.Root == RootKind.MainAction)
                {
                    MarkMainActionDone();
                }

                return;
            }

            if (op is ForEach)
            {
                return;                                   // stay on it; it moves to its next element
            }

            // Seq, If, Call, Let, ChooseBranch, Pay: keep unwinding.
        }
    }

    private void MarkMainActionDone() => _state = _state with { Flow = _state.Flow with { MainActionDone = true } };

    private void DeliverPick(string key)
    {
        SetTop(Top with { Picks = Top.Picks.Add(key) });
        _state = _state with { Decision = null };
    }

    private void Drain()
    {
        while (_state.Stack.Count > 0 || _state.Triggers.Count > 0)
        {
            if (_state.Stack.Count == 0)
            {
                throw new InvalidOperationException("A setup step queued a trigger; trigger resolution lands in slice 7.");
            }

            switch (StepTop())
            {
                case Done done:
                    SetTop(done.Self);
                    PopAndHandBack();
                    break;
                case Push push:
                    SetTop(push.Self);
                    PushFrame(push.Child);
                    break;
                case Ask:
                    throw new InvalidOperationException("setup.steps may not contain a choice (docs/engine-design/06-core-loop.md).");
                case Fail:
                    Unwind();
                    break;
                default:
                    throw new NotSupportedException("Unknown step outcome.");
            }
        }
    }

    // ---- Op handlers ---------------------------------------------------------------------

    private Step StepTop()
    {
        var frame = Top;
        if (_trace?.NodeHits is { } hits)
        {
            hits[frame.Node]++;                    // slice 9: node-execution count for fuzz coverage
        }

        var node = _game.Nodes[frame.Node];
        return node.Effect switch
        {
            Seq seq => HandleSeq(seq, node, frame),
            If ifEffect => HandleIf(ifEffect, node, frame),
            Let let => HandleLet(let, frame),
            Settle => HandleSettle(frame),
            May may => HandleMay(may, node, frame),
            ChooseEntity or ChooseCounter or ChooseNumber => HandleChoice(node, frame),
            ChooseBranch chooseBranch => HandleChooseBranch(chooseBranch, node, frame),
            Gain gain => HandleGain(gain, frame),
            Lose lose => HandleLose(lose, frame),
            Set set => HandleSet(set, frame),
            Transfer transfer => HandleTransfer(transfer, frame),
            Move move => HandleMove(move, frame),
            Attach attach => HandleAttach(attach, frame),
            Shuffle shuffle => HandleShuffle(shuffle, frame),
            Refill refill => HandleRefill(refill, frame),
            Reveal reveal => HandleReveal(reveal, frame),
            Roll roll => HandleRoll(roll, frame),
            Emit emit => HandleEmit(emit, frame),
            ForEach forEach => HandleForEach(forEach, node, frame),
            Repeat repeat => HandleRepeat(repeat, node, frame),
            Call call => HandleCall(call, node, frame),
            Invoke invoke => HandleInvoke(invoke, node, frame),
            Pay pay => HandlePay(pay, node, frame),
            _ => throw new NotSupportedException(
                $"Op '{node.Effect.GetType().Name}' (node {node.Id}, {node.Path}) is implemented in a later slice."),
        };
    }

    private Step HandleSeq(Seq seq, Node node, Frame frame)
    {
        if (frame.Pc >= seq.Steps.Length)
        {
            return new Done(frame);
        }

        var skippable = frame.Pc == 0 && frame.Skippable;   // a folded may passes the flag to step 0 (slice 5)
        var child = Child(frame, node.Children[frame.Pc], skippable);
        return new Push(frame with { Pc = frame.Pc + 1 }, child);
    }

    private Step HandleIf(If ifEffect, Node node, Frame frame)
    {
        if (frame.Pc == 0)
        {
            if (new Evaluator(_game, _state).Holds(EvalEnv.ForFrame(frame), ifEffect.Cond))
            {
                return new Push(frame with { Pc = 1 }, Child(frame, node.Children[0]));
            }

            if (ifEffect.Else is not null)
            {
                return new Push(frame with { Pc = 1 }, Child(frame, node.Children[1]));
            }

            return new Done(frame);
        }

        return new Done(frame);                             // Pc 1: the branch returned
    }

    private Step HandleLet(Let let, Frame frame)
    {
        var value = EvaluateLetValue(let, EvalEnv.ForFrame(frame));
        if (value is null)
        {
            EmitFizzle("let", "unresolved");
            return new Done(frame);
        }

        return new Done(frame with { Vars = frame.Vars.SetItem(let.Bind, value) });
    }

    private Value? EvaluateLetValue(Let let, EvalEnv env)
    {
        var evaluator = new Evaluator(_game, _state);
        if (let.Number is { } number)
        {
            return new Value(ValueKind.Number, evaluator.Eval(env, number), null, ImmutableArray<EntityId>.Empty, null);
        }

        if (let.Player is { } player)
        {
            return evaluator.ResolvePlayer(env, player) is { } seat
                ? new Value(ValueKind.Player, 0, seat.Value, ImmutableArray<EntityId>.Empty, null)
                : null;
        }

        if (let.Counter is { } counter)
        {
            return new Value(ValueKind.Counter, 0, evaluator.ResolveCounterId(env, counter), ImmutableArray<EntityId>.Empty, null);
        }

        if (let.Text is { } text)
        {
            return new Value(ValueKind.Text, 0, text, ImmutableArray<EntityId>.Empty, null);
        }

        if (let.Entities is { } entities)
        {
            return new Value(ValueKind.Entities, 0, null, evaluator.ResolveTarget(env, entities), null);   // a snapshot list
        }

        if (let.Zone is { } zone)
        {
            return evaluator.ResolveZone(env, zone) is { } resolved ? ZoneValue(resolved) : null;
        }

        throw new InvalidOperationException("A let has no value field.");
    }

    /// <summary>settle: resolve the queued triggers now, each as its own root in queue order (and any
    /// they queue in turn), then continue. It is the one op that pushes a root rather than a child:
    /// while triggers remain it pushes the next above itself and stays, and is Done when the queue is
    /// empty. Triggers resolved here count toward MaxTriggersPerAction.
    /// docs/engine-design/03-op-reference.md, settle; 06-core-loop.md, "Frame protocol".</summary>
    private Step HandleSettle(Frame frame)
    {
        if (_state.Triggers.IsEmpty)
        {
            return new Done(frame);
        }

        _triggersRun++;
        if (_triggersRun > _game.Limits.MaxTriggersPerAction)
        {
            _fault = new Fault(FaultCode.TriggerLimit, $"An action queued more than {_game.Limits.MaxTriggersPerAction} triggers.", null);
            return new Done(frame);                    // Run sees _fault next and drops the working state
        }

        var trigger = _state.Triggers[0];
        _state = _state with { Triggers = _state.Triggers.RemoveAt(0) };
        var child = new Frame(trigger.Node, 0, RootKind.Trigger, trigger.Controller, trigger.Source, EventVars(trigger.Event), ImmutableList<string>.Empty, false);
        return new Push(frame, child);                 // settle stays on the stack; the trigger runs as a root above it
    }

    /// <summary>The pick loop shared by chooseEntity, chooseCounter and chooseNumber: auto-picks
    /// forced options within one step, asks only when a real choice remains, binds on completion and
    /// fails when the count cannot be met or a folded `may` is skipped.
    /// docs/engine-design/03-op-reference.md, "Choice ops".</summary>
    private Step HandleChoice(Node node, Frame frame)
    {
        var picks = frame.Picks;
        if (picks.Count > 0)
        {
            if (picks[^1] == Choices.Skip)
            {
                return new Fail();
            }

            if (picks[^1] == Choices.Done)
            {
                return BindChoice(node, frame with { Picks = picks });
            }
        }

        while (true)
        {
            var plan = Choices.Plan(_game, _state, frame with { Picks = picks });
            if (plan.Picked.Length >= plan.Hi || plan.Options.Length == 0)
            {
                return plan.Picked.Length < plan.Lo ? new Fail() : BindChoice(node, frame with { Picks = picks });
            }

            if (!plan.CanStop && !plan.CanSkip && plan.Options.Length == 1)
            {
                EmitChoiceForced(plan.Who, plan.Options[0]);
                picks = picks.Add(plan.Options[0]);
                continue;
            }

            return new Ask(frame with { Picks = picks }, new Decision(plan.Who, DecisionKind.Choice, node.Id, PromptOf(node.Effect)));
        }
    }

    private Step BindChoice(Node node, Frame frame)
    {
        var real = Choices.StripReserved(frame.Picks);
        var value = node.Effect switch
        {
            ChooseEntity => new Value(ValueKind.Entities, 0, null, real.Select(EntityIdFormat.Parse).ToImmutableArray(), null),
            ChooseNumber => new Value(ValueKind.Number, real.Length > 0 ? int.Parse(real[0], CultureInfo.InvariantCulture) : 0, null, ImmutableArray<EntityId>.Empty, null),
            ChooseCounter => new Value(ValueKind.Bag, 0, null, ImmutableArray<EntityId>.Empty, CountBag(real)),
            _ => throw new InvalidOperationException("BindChoice on an op that binds no value."),
        };

        return new Done(frame with { Vars = frame.Vars.SetItem(BindName(node.Effect), value) });
    }

    private Step HandleChooseBranch(ChooseBranch branch, Node node, Frame frame)
    {
        if (frame.Pc == 0)
        {
            var picks = frame.Picks;
            if (picks.Count > 0)
            {
                if (picks[^1] == Choices.Skip)
                {
                    return new Fail();
                }

                if (picks[^1] == Choices.Done)
                {
                    return StartBranches(branch, node, frame with { Picks = picks });
                }
            }

            while (true)
            {
                var plan = Choices.Plan(_game, _state, frame with { Picks = picks });
                if (plan.Picked.Length >= plan.Hi || plan.Options.Length == 0)
                {
                    return plan.Picked.Length < plan.Lo ? new Fail() : StartBranches(branch, node, frame with { Picks = picks });
                }

                if (!plan.CanStop && !plan.CanSkip && plan.Options.Length == 1)
                {
                    EmitChoiceForced(plan.Who, plan.Options[0]);
                    picks = picks.Add(plan.Options[0]);
                    continue;
                }

                return new Ask(frame with { Picks = picks }, new Decision(plan.Who, DecisionKind.Choice, node.Id, branch.Prompt));
            }
        }

        // Running the chosen branches, in pick order (branch 0 was pushed by StartBranches).
        var chosen = Choices.StripReserved(frame.Picks);
        return frame.Pc < chosen.Length
            ? new Push(frame with { Pc = frame.Pc + 1 }, Child(frame, BranchNode(branch, node, chosen[frame.Pc])))
            : new Done(frame);
    }

    private Step StartBranches(ChooseBranch branch, Node node, Frame frame)
    {
        var chosen = Choices.StripReserved(frame.Picks);
        return chosen.Length == 0
            ? new Done(frame)
            : new Push(frame with { Pc = 1 }, Child(frame, BranchNode(branch, node, chosen[0])));
    }

    private static int BranchNode(ChooseBranch branch, Node node, string branchId)
    {
        for (var i = 0; i < branch.Options.Length; i++)
        {
            if (branch.Options[i].Id == branchId)
            {
                return node.Children[i];
            }
        }

        throw new InvalidOperationException($"No branch '{branchId}'.");
    }

    private Step HandleMay(May may, Node node, Frame frame)
    {
        if (frame.Pc == 0)
        {
            if (node.FoldsIntoChoice)
            {
                return new Push(frame with { Pc = 1 }, Child(frame, node.Children[0], skippable: true));
            }

            return new Ask(frame with { Pc = 2 }, new Decision(ResolveWho(may.Who, frame), DecisionKind.Choice, node.Id, may.Prompt));
        }

        if (frame.Pc == 2)
        {
            return frame.Picks.Count > 0 && frame.Picks[^1] == Choices.Yes
                ? new Push(frame with { Pc = 1 }, Child(frame, node.Children[0]))
                : new Done(frame);
        }

        return new Done(frame);                                // Pc 1: the effect returned (a skip unwinds past the may)
    }

    private static ImmutableSortedDictionary<string, int> CountBag(ImmutableArray<string> ids)
    {
        var bag = ImmutableSortedDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            bag[id] = bag.TryGetValue(id, out var count) ? count + 1 : 1;
        }

        return bag.ToImmutable();
    }

    private static string BindName(Effect effect) => effect switch
    {
        ChooseEntity ce => ce.Bind,
        ChooseNumber cn => cn.Bind,
        ChooseCounter cc => cc.Bind,
        _ => throw new InvalidOperationException("That op binds no name."),
    };

    private static string? PromptOf(Effect effect) => effect switch
    {
        ChooseEntity ce => ce.Prompt,
        ChooseNumber cn => cn.Prompt,
        ChooseCounter cc => cc.Prompt,
        ChooseBranch cb => cb.Prompt,
        _ => null,
    };

    private Step HandleGain(Gain gain, Frame frame)
    {
        var env = EvalEnv.ForFrame(frame);
        var evaluator = new Evaluator(_game, _state);
        var holder = evaluator.ResolveHolder(env, gain.To ?? SelfHolder);
        if (holder is null || !evaluator.HolderExists(holder))
        {
            EmitFizzle("gain", "holderCannotHold");
            return new Done(frame);
        }

        if (gain.Bag is { } bagName)
        {
            foreach (var (counterId, amount) in LookupBag(env, bagName))
            {
                if (amount > 0 && evaluator.ScopeAllows(counterId, holder))
                {
                    ApplyCounterDelta(evaluator, holder, counterId, amount);
                }
            }

            return new Done(frame);
        }

        var single = evaluator.ResolveCounterId(env, gain.Counter ?? throw new InvalidOperationException("gain has neither counter nor bag."));
        if (!evaluator.ScopeAllows(single, holder))
        {
            EmitFizzle("gain", "holderCannotHold");
            return new Done(frame);
        }

        var add = gain.Amount is { } a ? evaluator.Eval(env, a) : 1;
        if (add > 0)
        {
            ApplyCounterDelta(evaluator, holder, single, add);
        }

        return new Done(frame);
    }

    private Step HandleLose(Lose lose, Frame frame)
    {
        var env = EvalEnv.ForFrame(frame);
        var evaluator = new Evaluator(_game, _state);
        var holder = evaluator.ResolveHolder(env, lose.From ?? SelfHolder);
        if (holder is null || !evaluator.HolderExists(holder))
        {
            EmitFizzle("lose", "missingHolder");
            return new Done(frame);
        }

        if (lose.Bag is { } bagName)
        {
            var entries = LookupBag(env, bagName).ToList();
            if (!lose.UpTo)
            {
                foreach (var (counterId, amount) in entries)
                {
                    if (evaluator.ReadCounter(holder, counterId) - amount < _game.Counters[counterId].Min)
                    {
                        return new Fail();                     // any shortfall fails the whole lose, changing nothing
                    }
                }
            }

            foreach (var (counterId, amount) in entries)
            {
                if (amount > 0)
                {
                    ApplyCounterDelta(evaluator, holder, counterId, -amount);
                }
            }

            return new Done(frame);
        }

        var single = evaluator.ResolveCounterId(env, lose.Counter ?? throw new InvalidOperationException("lose has neither counter nor bag."));
        var subtract = lose.Amount is { } a ? evaluator.Eval(env, a) : 1;
        if (!lose.UpTo && evaluator.ReadCounter(holder, single) - subtract < _game.Counters[single].Min)
        {
            return new Fail();                                 // would fall below min: fail, nothing subtracted
        }

        ApplyCounterDelta(evaluator, holder, single, -subtract);
        return new Done(frame);
    }

    /// <summary>Adds <paramref name="delta"/> (positive for gain, negative for lose) to a counter,
    /// clamped to its [min, max], emitting one counterChanged when the value changes.</summary>
    private void ApplyCounterDelta(Evaluator evaluator, Holder holder, string counterId, int delta)
    {
        var def = _game.Counters[counterId];
        var old = evaluator.ReadCounter(holder, counterId);
        var raw = old + delta;
        var clamped = raw < def.Min ? def.Min : def.Max is { } max && raw > max ? max : raw;
        if (clamped != old)
        {
            WriteCounter(holder, counterId, clamped);
            EmitCounterChanged(holder, counterId, clamped - old, clamped);
        }
    }

    private IEnumerable<KeyValuePair<string, int>> LookupBag(EvalEnv env, string bagName)
    {
        var name = bagName.StartsWith('$') ? bagName[1..] : bagName;
        return env.Vars.TryGetValue(name, out var value) && value is { Kind: ValueKind.Bag, Bag: { } bag }
            ? bag
            : [];
    }

    private Step HandleSet(Set set, Frame frame)
    {
        var env = EvalEnv.ForFrame(frame);
        var evaluator = new Evaluator(_game, _state);
        var holder = evaluator.ResolveHolder(env, set.Of);
        var counterId = evaluator.ResolveCounterId(env, set.Counter);

        if (holder is null || !evaluator.HolderExists(holder) || !evaluator.ScopeAllows(counterId, holder))
        {
            EmitFizzle("set", "holderCannotHold");
            return new Done(frame);
        }

        var def = _game.Counters[counterId];
        var target = evaluator.Eval(env, set.Value);
        var clamped = target < def.Min ? def.Min : def.Max is { } cap && target > cap ? cap : target;
        var old = evaluator.ReadCounter(holder, counterId);
        if (clamped != old)
        {
            WriteCounter(holder, counterId, clamped);
            EmitCounterChanged(holder, counterId, clamped - old, clamped);
        }

        return new Done(frame);
    }

    private Step HandleTransfer(Transfer transfer, Frame frame)
    {
        var env = EvalEnv.ForFrame(frame);
        var evaluator = new Evaluator(_game, _state);
        var from = evaluator.ResolveHolder(env, transfer.From);
        var to = evaluator.ResolveHolder(env, transfer.To);
        var counterId = evaluator.ResolveCounterId(env, transfer.Counter);

        if (from is null || to is null || !evaluator.HolderExists(from) || !evaluator.HolderExists(to))
        {
            EmitFizzle("transfer", "missingHolder");
            return new Done(frame);
        }

        var def = _game.Counters[counterId];
        var fromOld = evaluator.ReadCounter(from, counterId);
        var toOld = evaluator.ReadCounter(to, counterId);
        var giveable = Math.Max(fromOld - def.Min, 0);
        var requested = transfer.Amount is { } a ? evaluator.Eval(env, a) : fromOld;
        var moved = Math.Min(requested, giveable);
        var room = def.Max is { } cap ? Math.Max(cap - toOld, 0) : moved;
        var arrived = Math.Max(Math.Min(moved, room), 0);

        if (arrived > 0)
        {
            var fromNew = fromOld - arrived;
            WriteCounter(from, counterId, fromNew);
            EmitCounterChanged(from, counterId, -arrived, fromNew);

            var toNew = toOld + arrived;
            WriteCounter(to, counterId, toNew);
            EmitCounterChanged(to, counterId, arrived, toNew);
        }

        return new Done(frame);
    }

    private Step HandleMove(Move move, Frame frame)
    {
        var env = EvalEnv.ForFrame(frame);
        var evaluator = new Evaluator(_game, _state);
        var entities = evaluator.ResolveTarget(env, move.What);
        var toZone = evaluator.ResolveZone(env, move.To);

        if (entities.IsEmpty || toZone is null)
        {
            EmitFizzle("move", toZone is null ? "unknownZone" : "nothingToMove");
            return BindEntities(frame, move.Bind, ImmutableArray<EntityId>.Empty);
        }

        var moved = ImmutableArray.CreateBuilder<EntityId>();
        foreach (var id in entities)
        {
            if (MoveOneEntity(id, toZone.Value, move.Position) is { } fromZone)
            {
                EmitEntityMoved(id, fromZone, toZone.Value);
                moved.Add(id);
            }
        }

        return BindEntities(frame, move.Bind, moved.ToImmutable());
    }

    private Step HandleAttach(Attach attach, Frame frame)
    {
        var env = EvalEnv.ForFrame(frame);
        var evaluator = new Evaluator(_game, _state);
        var entities = evaluator.ResolveTarget(env, attach.What);
        var host = evaluator.ResolveEntity(env, attach.To);
        var zone = evaluator.ResolveZone(env, attach.Zone);

        if (entities.IsEmpty || host is null || zone is null)
        {
            EmitFizzle("attach", host is null ? "missingHost" : "nothingToAttach");
            return BindEntities(frame, attach.Bind, ImmutableArray<EntityId>.Empty);
        }

        var attached = ImmutableArray.CreateBuilder<EntityId>();
        foreach (var id in entities)
        {
            var entity = _state.Entities[id];
            ZoneId fromZone;
            if (entity.Zone.Equals(zone.Value))
            {
                fromZone = entity.Zone;
                _state = _state with { Entities = _state.Entities.SetItem(id, entity with { Host = host.Value }) };
            }
            else
            {
                if (MoveOneEntity(id, zone.Value, Position.Default) is not { } moved)
                {
                    continue;                                   // no empty slot: skip this entity
                }

                fromZone = moved;
                var placed = _state.Entities[id];
                _state = _state with { Entities = _state.Entities.SetItem(id, placed with { Host = host.Value }) };
            }

            EmitEntityAttached(id, host.Value, fromZone, zone.Value);
            attached.Add(id);
        }

        return BindEntities(frame, attach.Bind, attached.ToImmutable());
    }

    private Step HandleShuffle(Shuffle shuffle, Frame frame)
    {
        var zone = new Evaluator(_game, _state).ResolveZone(EvalEnv.ForFrame(frame), shuffle.Zone);
        if (zone is null || !_state.Zones.TryGetValue(zone.Value, out var contents))
        {
            EmitFizzle("shuffle", "unknownZone");
            return new Done(frame);
        }

        if (contents.Count(x => x is not null) < 2)
        {
            return new Done(frame);                             // fewer than two: left alone, RNG not advanced, no event
        }

        var (shuffled, rng) = FisherYates(contents, _state.Rng);
        _state = _state with { Zones = _state.Zones.SetItem(zone.Value, shuffled), Rng = rng };
        EmitZoneShuffled(zone.Value);
        return new Done(frame);
    }

    private Step HandleRefill(Refill refill, Frame frame)
    {
        var env = EvalEnv.ForFrame(frame);
        var evaluator = new Evaluator(_game, _state);
        var zone = evaluator.ResolveZone(env, refill.Zone);
        var from = evaluator.ResolveZone(env, refill.From);
        if (zone is null || from is null)
        {
            return new Done(frame);
        }

        var destDef = ZoneDefForConcrete(_game, zone.Value);
        while (LowestEmptySlot(ZoneList(zone.Value)) is { } slot && FirstEntityIn(from.Value) is { } source)
        {
            var entity = _state.Entities[source];
            var fromZone = entity.Zone;
            RemoveFromZone(source, entity);
            var counters = destDef is { } d && d.Reset.Contains(ZoneReset.Counters) ? EmptyCounters : entity.Counters;
            _state = _state with
            {
                Zones = _state.Zones.SetItem(zone.Value, ZoneList(zone.Value).SetItem(slot, source)),
                Entities = _state.Entities.SetItem(source, entity with { Zone = zone.Value, Slot = slot, Host = null, Counters = counters }),
            };
            EmitEntityMoved(source, fromZone, zone.Value);
        }

        return new Done(frame);
    }

    private Step HandleReveal(Reveal reveal, Frame frame)
    {
        var env = EvalEnv.ForFrame(frame);
        var evaluator = new Evaluator(_game, _state);
        var entities = evaluator.ResolveTarget(env, reveal.What);
        if (entities.IsEmpty)
        {
            return new Done(frame);                             // nothing to reveal, no event
        }

        var to = reveal.To is { } toRef ? evaluator.ResolvePlayer(env, toRef) : null;
        EmitRevealed(entities, to);
        return new Done(frame);
    }

    private Step HandleRoll(Roll roll, Frame frame)
    {
        var env = EvalEnv.ForFrame(frame);
        var sides = new Evaluator(_game, _state).Eval(env, roll.Sides);
        if (sides < 1)
        {
            EmitFizzle("roll", "noSides");
            return new Done(frame);
        }

        var (rng, value) = Pcg32.NextBelow(_state.Rng, (uint)sides);
        var result = (int)value + 1;                            // a uniform integer in 1..sides
        _state = _state with { Rng = rng };
        EmitRolled(sides, result);
        return new Done(frame with { Vars = frame.Vars.SetItem(roll.Bind, NumberValue(result)) });
    }

    private Step HandleEmit(Emit emit, Frame frame)
    {
        var env = EvalEnv.ForFrame(frame);
        var evaluator = new Evaluator(_game, _state);
        var fieldTypes = _game.Def.Events.TryGetValue(emit.Event, out var eventDef) ? eventDef.Fields : null;

        var fields = ImmutableSortedDictionary.CreateBuilder<string, Value>(StringComparer.Ordinal);
        foreach (var (name, arg) in emit.With)
        {
            var type = fieldTypes is { } types && types.TryGetValue(name, out var declared) ? declared : FieldType.Text;
            if (ArgToValue(evaluator, env, arg, type) is { } value)
            {
                fields[name] = value;                           // a field that resolves to nothing is left absent
            }
        }

        Emit(emit.Event, fields.ToImmutable());
        return new Done(frame);
    }

    private Step HandleForEach(ForEach forEach, Node node, Frame frame)
    {
        if (forEach.Order == IterOrder.Chooser)
        {
            return ForEachChooser(forEach, node, frame);
        }

        var env = EvalEnv.ForFrame(frame);
        if (frame.Pc == 0)
        {
            var keys = EvaluateIterable(env, forEach.Over);
            if (keys.IsEmpty)
            {
                return new Done(frame);
            }

            var child = Child(frame, node.Children[0]) with { Vars = frame.Vars.SetItem(forEach.Bind, ElementValue(forEach.Over, keys[0])) };
            return new Push(frame with { Pc = 1, Picks = ImmutableList.CreateRange(keys) }, child);
        }

        var next = frame.Pc;
        if (next < frame.Picks.Count)
        {
            var child = Child(frame, node.Children[0]) with { Vars = frame.Vars.SetItem(forEach.Bind, ElementValue(forEach.Over, frame.Picks[next])) };
            return new Push(frame with { Pc = next + 1 }, child);
        }

        return new Done(frame);
    }

    /// <summary>Chooser order: the chooser picks the next element, its body runs, and the loop repeats.
    /// `Pc` is 2*completed + phase (phase 1 = a body just returned); `Picks` holds the processed keys.
    /// docs/engine-design/03-op-reference.md, forEach; 06-core-loop.md, "Frame protocol".</summary>
    private Step ForEachChooser(ForEach forEach, Node node, Frame frame)
    {
        if (frame.Pc % 2 == 1)
        {
            var completedNow = frame.Pc / 2 + 1;                // the body just ran; that iteration is complete
            return ForEachPick(forEach, node, frame with { Pc = completedNow * 2 }, completedNow);
        }

        return ForEachPick(forEach, node, frame, frame.Pc / 2);
    }

    private Step ForEachPick(ForEach forEach, Node node, Frame frame, int completed)
    {
        if (frame.Picks.Count > 0 && frame.Picks[^1] == Choices.Done)
        {
            return new Done(frame);
        }

        var picks = Choices.StripReserved(frame.Picks);
        if (picks.Length > completed)
        {
            // A freshly picked element (at index `completed`) is waiting for its body.
            var child = Child(frame, node.Children[0]) with { Vars = frame.Vars.SetItem(forEach.Bind, ElementValue(forEach.Over, picks[completed])) };
            return new Push(frame with { Pc = completed * 2 + 1 }, child);
        }

        var (remaining, canStop) = Choices.ForEachOffer(_game, _state, frame);
        var hi = forEach.Max is { } mx ? new Evaluator(_game, _state).Eval(EvalEnv.ForFrame(frame), mx) : int.MaxValue;
        if (completed >= hi || remaining.Length == 0)
        {
            return new Done(frame);
        }

        var who = ResolveWho(forEach.Who, frame);
        if (!canStop && remaining.Length == 1)
        {
            EmitChoiceForced(who, remaining[0]);
            return ForEachPick(forEach, node, frame with { Picks = frame.Picks.Add(remaining[0]) }, completed);
        }

        return new Ask(frame, new Decision(who, DecisionKind.Choice, node.Id, forEach.Prompt));
    }

    private Step HandleRepeat(Repeat repeat, Node node, Frame frame)
    {
        if (repeat.Max is not null)
        {
            // Each iteration is optional, as if wrapped in `may`: a folded repeat lets the first
            // choice offer `skip`; otherwise each iteration is a yes/no. A skip or decline ends the loop.
            return node.FoldsIntoChoice ? RepeatMaxFolding(repeat, node, frame) : RepeatMaxOptional(repeat, node, frame);
        }

        if (repeat.Times is null)
        {
            throw new InvalidOperationException("A repeat needs 'times' or 'max'.");
        }

        if (frame.Pc == 0)
        {
            var count = new Evaluator(_game, _state).Eval(EvalEnv.ForFrame(frame), repeat.Times);
            if (count <= 0)
            {
                return new Done(frame);
            }

            return new Push(
                frame with { Pc = 1, Picks = ImmutableList.Create(count.ToString(CultureInfo.InvariantCulture)) },
                Child(frame, node.Children[0]));
        }

        var total = int.Parse(frame.Picks[0], CultureInfo.InvariantCulture);
        return frame.Pc < total
            ? new Push(frame with { Pc = frame.Pc + 1 }, Child(frame, node.Children[0]))
            : new Done(frame);
    }

    private Step RepeatMaxFolding(Repeat repeat, Node node, Frame frame)
    {
        if (frame.Pc == 0)
        {
            var cap = new Evaluator(_game, _state).Eval(EvalEnv.ForFrame(frame), repeat.Max!);
            if (cap <= 0)
            {
                return new Done(frame);
            }

            return new Push(
                frame with { Pc = 1, Picks = ImmutableList.Create(cap.ToString(CultureInfo.InvariantCulture)) },
                Child(frame, node.Children[0], skippable: true));
        }

        var total = int.Parse(frame.Picks[0], CultureInfo.InvariantCulture);
        return frame.Pc < total
            ? new Push(frame with { Pc = frame.Pc + 1 }, Child(frame, node.Children[0], skippable: true))
            : new Done(frame);
    }

    private Step RepeatMaxOptional(Repeat repeat, Node node, Frame frame)
    {
        if (frame.Picks.IsEmpty)
        {
            var cap0 = new Evaluator(_game, _state).Eval(EvalEnv.ForFrame(frame), repeat.Max!);
            if (cap0 <= 0)
            {
                return new Done(frame);
            }

            var first = ImmutableList.Create(cap0.ToString(CultureInfo.InvariantCulture));
            return new Ask(frame with { Picks = first }, new Decision(ResolveWho(repeat.Who, frame), DecisionKind.Choice, node.Id, null));
        }

        var cap = int.Parse(frame.Picks[0], CultureInfo.InvariantCulture);
        var started = frame.Pc;
        if (frame.Picks.Count == 1)                            // no pending answer: ask about the next iteration
        {
            return started >= cap
                ? new Done(frame)
                : new Ask(frame, new Decision(ResolveWho(repeat.Who, frame), DecisionKind.Choice, node.Id, null));
        }

        // An answer sits at Picks[1]; consume it (clearing it back to just the cap).
        return frame.Picks[1] == Choices.Yes
            ? new Push(frame with { Pc = started + 1, Picks = ImmutableList.Create(frame.Picks[0]) }, Child(frame, node.Children[0]))
            : new Done(frame);
    }

    private Step HandleCall(Call call, Node node, Frame frame)
    {
        if (frame.Pc == 0)
        {
            var env = EvalEnv.ForFrame(frame);
            var evaluator = new Evaluator(_game, _state);
            var proc = _game.Def.Procedures[call.Procedure];

            var calleeVars = ImmutableSortedDictionary.CreateBuilder<string, Value>(StringComparer.Ordinal);
            foreach (var (name, arg) in call.Args)
            {
                if (ArgToValue(evaluator, env, arg, ParamKind(proc, name)) is { } value)
                {
                    calleeVars[name] = value;
                }
            }

            var you = call.As is { } asRef ? evaluator.ResolvePlayer(env, asRef) ?? frame.You : frame.You;
            var child = new Frame(_game.ProcedureNode[call.Procedure], 0, null, you, frame.This, calleeVars.ToImmutable(), ImmutableList<string>.Empty, false);
            return new Push(frame with { Pc = 1 }, child);
        }

        return new Done(frame);
    }

    private Step HandleInvoke(Invoke invoke, Node node, Frame frame)
    {
        if (frame.Pc == 0)
        {
            var env = EvalEnv.ForFrame(frame);
            var evaluator = new Evaluator(_game, _state);
            var target = evaluator.ResolveEntity(env, invoke.Target);
            var abilityKey = target is { } t && _state.Entities.TryGetValue(t, out var instance) ? $"{instance.Def}/{invoke.Ability}" : null;

            if (target is not { } targetId ||
                abilityKey is null ||
                !_game.AbilityNode.TryGetValue(abilityKey, out var abilityNode) ||
                evaluator.IsAbilityResolving(targetId, invoke.Ability))
            {
                EmitFizzle("invoke", "cannotInvoke");               // an unmet requirement is a fizzle
                return new Done(frame);
            }

            var you = invoke.As is { } asRef ? evaluator.ResolvePlayer(env, asRef) ?? frame.You : frame.You;
            EmitAbilityInvoked(targetId, invoke.Ability, you);
            var child = new Frame(abilityNode, 0, null, you, targetId, EvalEnv.EmptyVars, ImmutableList<string>.Empty, false);
            return new Push(frame with { Pc = 1, Picks = ImmutableList.Create(EntityIdFormat.Format(targetId)) }, child);
        }

        return new Done(frame);
    }

    // ---- pay: planning, commit and onUse -------------------------------------------------

    /// <summary>The pay op. Pc 0/1/2 are the planning stages (modifiers, counters, give-ups); Pc 3+
    /// run each used modifier's onUse. The three planning stages auto-resolve forced picks and fall
    /// through within one step, so a fully-forced payment commits without asking. On completion the
    /// plan is committed atomically; on a skip or when no feasible plan exists the op fails and
    /// nothing has changed. docs/engine-design/03-op-reference.md, "pay".</summary>
    private Step HandlePay(Pay pay, Node node, Frame frame)
    {
        if (frame.Pc >= 3)
        {
            return RunPayOnUse(pay, node, frame);
        }

        var solver = new CostSolver(_game, _state);
        if (solver.BuildFromPay(pay, frame) is not { } ctx)
        {
            return new Fail();                                 // nothing to pay for: no feasible plan
        }

        if (frame.Picks.Count > 0 && frame.Picks[^1] == Choices.Skip)
        {
            return new Fail();                                 // declined at a skippable first pick
        }

        var f = frame;
        while (true)
        {
            Step? step;
            if (f.Pc == 0)
            {
                step = StepPayModifiers(solver, ctx, node, ref f);
            }
            else if (f.Pc == 1)
            {
                step = StepPayCounters(solver, ctx, node, ref f);
            }
            else if (f.Pc == 2)
            {
                step = StepPayGiveUps(solver, ctx, node, ref f);
            }
            else
            {
                return RunPayOnUse(pay, node, f);
            }

            if (step is not null)
            {
                return step;
            }
        }
    }

    /// <summary>Stage 0: choose cost modifiers. <c>done</c> is available once the current set is
    /// feasible; a lone forced modifier is taken automatically; an empty set that is feasible with
    /// nothing addable falls straight through to the counter stage.</summary>
    private Step? StepPayModifiers(CostSolver solver, PayContext ctx, Node node, ref Frame f)
    {
        if (solver.ModifierStageDone(f.Picks))
        {
            f = f with { Pc = 1 };
            return null;
        }

        var m = solver.ModifiersFrom(ctx, f.Picks);
        var feasible = solver.Feasible(ctx, m);
        var options = solver.ModifierOptions(ctx, m);
        var canSkip = f.Skippable && m.IsEmpty;

        if (feasible && options.IsEmpty)
        {
            f = f with { Pc = 1 };                             // auto-done: feasible, nothing left to add
            return null;
        }

        if (options.IsEmpty)
        {
            return canSkip ? new Ask(f, PayDecision(ctx, node)) : new Fail();   // only skip, or no feasible plan
        }

        if (!feasible && !canSkip && options.Length == 1)
        {
            EmitChoiceForced(ctx.Payer, options[0]);
            f = f with { Picks = f.Picks.Add(options[0]) };
            return null;                                       // forced single modifier; re-evaluate the stage
        }

        return new Ask(f, PayDecision(ctx, node));
    }

    /// <summary>Stage 1: choose the counter vector the payer spends. Exactly one is bound; a lone
    /// affordable vector is taken automatically.</summary>
    private Step? StepPayCounters(CostSolver solver, PayContext ctx, Node node, ref Frame f)
    {
        if (f.Picks.Any(p => p.StartsWith(CostSolver.VectorPrefix, StringComparison.Ordinal)))
        {
            f = f with { Pc = 2 };
            return null;
        }

        var m = solver.ModifiersFrom(ctx, f.Picks);
        var options = solver.VectorOptions(ctx, m);
        if (options.IsEmpty)
        {
            return new Fail();                                 // defensive: feasibility guarantees one
        }

        if (options.Length == 1)
        {
            EmitChoiceForced(ctx.Payer, options[0]);
            f = f with { Picks = f.Picks.Add(options[0]), Pc = 2 };
            return null;
        }

        return new Ask(f, PayDecision(ctx, node));
    }

    /// <summary>Stage 2: fill each give-up slot with a distinct entity. When every slot is filled the
    /// plan is committed and the op moves to the onUse stage (Pc 3).</summary>
    private Step? StepPayGiveUps(CostSolver solver, PayContext ctx, Node node, ref Frame f)
    {
        var m = solver.ModifiersFrom(ctx, f.Picks);
        var slots = solver.GiveUpSlots(ctx, m);
        var taken = solver.GiveUpsFrom(f.Picks);

        if (taken.Length >= slots.Length)
        {
            CommitPay(solver, ctx, m, f.Picks);
            f = f with { Pc = 3 };
            return null;
        }

        var options = solver.GiveUpOptions(ctx, m, taken);
        if (options.IsEmpty)
        {
            return new Fail();                                 // defensive: feasibility guarantees fillable
        }

        if (options.Length == 1)
        {
            EmitChoiceForced(ctx.Payer, options[0]);
            f = f with { Picks = f.Picks.Add(options[0]) };
            return null;
        }

        return new Ask(f, PayDecision(ctx, node));
    }

    /// <summary>Applies the committed plan in order: each modifier's price charges, then every
    /// give-up, then the payer's vector. The onUse effects run afterwards as child frames (Pc 3+).
    /// docs/engine-design/03-op-reference.md, "Commit".</summary>
    private void CommitPay(CostSolver solver, PayContext ctx, ImmutableArray<ModifierInstance> m, ImmutableList<string> picks)
    {
        // 1. Each modifier's price charges, in M order.
        foreach (var mod in m)
        {
            if (mod.Ability.Price is { } price)
            {
                var env = solver.ModEnv(ctx, mod);
                foreach (var charge in price.Counters)
                {
                    if (new Evaluator(_game, _state).ResolveHolder(env, charge.From) is { } holder)
                    {
                        SpendCounter(holder, charge.Counter, charge.Amount);
                    }
                }
            }
        }

        // 2. Every give-up: the cost's slots, then each modifier's price slots, in M order.
        var slots = solver.GiveUpSlots(ctx, m);
        var giveUps = solver.GiveUpsFrom(picks);
        for (var i = 0; i < slots.Length && i < giveUps.Length; i++)
        {
            CommitGiveUp(slots[i], giveUps[i]);
        }

        // 3. The payer's vector.
        var payer = new PlayerHolder(ctx.Payer);
        foreach (var (counter, amount) in solver.VectorFrom(picks))
        {
            if (amount > 0)
            {
                SpendCounter(payer, counter, amount);
            }
        }
    }

    /// <summary>Subtracts <paramref name="amount"/> from a holder's counter (floored at its min, which
    /// feasibility guarantees is not reached), emitting one counterChanged. Reads a fresh state each
    /// call so repeated charges on one counter accumulate correctly.</summary>
    private void SpendCounter(Holder holder, string counter, int amount)
    {
        var old = new Evaluator(_game, _state).ReadCounter(holder, counter);
        var def = _game.Counters[counter];
        var newValue = Math.Max(def.Min, old - amount);
        if (newValue != old)
        {
            WriteCounter(holder, counter, newValue);
            EmitCounterChanged(holder, counter, newValue - old, newValue);
        }
    }

    private void CommitGiveUp(GiveUpSlot slot, EntityId entity)
    {
        var evaluator = new Evaluator(_game, _state);
        var zone = evaluator.ResolveZone(slot.Env, slot.To);
        if (zone is not { } zoneId)
        {
            return;
        }

        if (slot.Under is { } underRef)
        {
            if (evaluator.ResolveEntity(slot.Env, underRef) is { } host)
            {
                AttachOneEntity(entity, host, zoneId);
            }

            return;
        }

        if (MoveOneEntity(entity, zoneId, Position.Default) is { } fromZone)
        {
            EmitEntityMoved(entity, fromZone, zoneId);
        }
    }

    /// <summary>Moves an entity into <paramref name="zone"/> (unless already there) and sets its host:
    /// the attach half of a give-up with <c>under</c>. Mirrors <see cref="HandleAttach"/> per entity.</summary>
    private void AttachOneEntity(EntityId id, EntityId host, ZoneId zone)
    {
        var entity = _state.Entities[id];
        ZoneId fromZone;
        if (entity.Zone.Equals(zone))
        {
            fromZone = entity.Zone;
            _state = _state with { Entities = _state.Entities.SetItem(id, entity with { Host = host }) };
        }
        else
        {
            if (MoveOneEntity(id, zone, Position.Default) is not { } moved)
            {
                return;                                        // no empty slot: the give-up could not land
            }

            fromZone = moved;
            var placed = _state.Entities[id];
            _state = _state with { Entities = _state.Entities.SetItem(id, placed with { Host = host }) };
        }

        EmitEntityAttached(id, host, fromZone, zone);
    }

    /// <summary>Pc 3+: run each used modifier's onUse effect in M order, as a fresh-scope child frame
    /// with $you = payer, $this = the carrier and $card = the entity being paid for.</summary>
    private Step RunPayOnUse(Pay pay, Node node, Frame frame)
    {
        var solver = new CostSolver(_game, _state);
        if (solver.BuildFromPay(pay, frame) is not { } ctx)
        {
            return new Done(frame);                            // the context is gone; no onUse left to run
        }

        var onUseMods = solver.ModifiersFrom(ctx, frame.Picks).Where(mod => mod.OnUseNode is not null).ToImmutableArray();
        var index = frame.Pc - 3;
        if (index < onUseMods.Length)
        {
            var mod = onUseMods[index];
            var child = new Frame(mod.OnUseNode!.Value, 0, null, ctx.Payer, mod.Carrier, ctx.CardVars, ImmutableList<string>.Empty, false);
            return new Push(frame with { Pc = frame.Pc + 1 }, child);
        }

        return new Done(frame);
    }

    private static Decision PayDecision(PayContext ctx, Node node) =>
        new(ctx.Payer, DecisionKind.Choice, node.Id, null);

    private static FieldType ParamKind(ProcedureDef proc, string name)
    {
        foreach (var param in proc.Params)
        {
            if (param.Name == name)
            {
                return param.Kind;
            }
        }

        return FieldType.Text;
    }

    private static Value? ArgToValue(Evaluator evaluator, EvalEnv env, Arg arg, FieldType type)
    {
        switch (type)
        {
            case FieldType.Number:
                return arg.Number is { } number ? NumberValue(evaluator.Eval(env, number)) : null;
            case FieldType.Player:
                var playerRef = arg.Player ?? (arg.Text is { } pt ? new PlayerRef(pt, null, null, null) : null);
                return playerRef is { } pr && evaluator.ResolvePlayer(env, pr) is { } seat ? PlayerValue(seat) : null;
            case FieldType.Entity:
                var target = arg.Entities ?? (arg.Text is { } et ? new Target(et, null) : null);
                var ids = target is { } tgt ? evaluator.ResolveTarget(env, tgt) : ImmutableArray<EntityId>.Empty;
                return ids.IsEmpty ? null : new Value(ValueKind.Entities, 0, null, ids, null);
            case FieldType.Zone:
                var zoneRef = arg.Zone ?? (arg.Text is { } zt ? new ZoneRef(zt, null, null) : null);
                return zoneRef is { } zr && evaluator.ResolveZone(env, zr) is { } zone ? ZoneValue(zone) : null;
            case FieldType.Counter:
                var counterId = arg.Counter?.Id ?? arg.Text;
                return counterId is { } cid ? CounterValue(cid) : null;
            default:
                return arg.Text is { } text ? TextValue(text) : null;
        }
    }

    private ImmutableArray<string> EvaluateIterable(EvalEnv env, Iterable over) =>
        Choices.IterableKeys(_game, _state, env, over);

    private static Value ElementValue(Iterable over, string key)
    {
        if (over.Players)
        {
            return PlayerValue(new PlayerId(key));
        }

        if (over.Counters is not null)
        {
            return CounterValue(key);
        }

        return new Value(ValueKind.Entities, 0, null, [EntityIdFormat.Parse(key)], null);
    }

    // ---- Zone mechanics ------------------------------------------------------------------

    private ImmutableList<EntityId?> ZoneList(ZoneId zone) =>
        _state.Zones.TryGetValue(zone, out var list) ? list : ImmutableList<EntityId?>.Empty;

    private EntityId? FirstEntityIn(ZoneId zone)
    {
        foreach (var slot in ZoneList(zone))
        {
            if (slot is { } id)
            {
                return id;
            }
        }

        return null;
    }

    /// <summary>Moves one entity to <paramref name="toZone"/>, clearing its host and applying the
    /// destination's reset. Returns its previous zone, or null when the move is skipped (already
    /// there, or a Slots zone with no empty slot). docs/engine-design/03-op-reference.md, <c>move</c>.</summary>
    private ZoneId? MoveOneEntity(EntityId id, ZoneId toZone, Position position)
    {
        var entity = _state.Entities[id];
        if (entity.Zone.Equals(toZone))
        {
            return null;
        }

        var destDef = ZoneDefForConcrete(_game, toZone);
        if (destDef is { Layout: ZoneLayout.Slots } && LowestEmptySlot(ZoneList(toZone)) is null)
        {
            return null;
        }

        var fromZone = entity.Zone;
        RemoveFromZone(id, entity);
        var slot = InsertIntoZone(toZone, id, position, destDef);
        var counters = destDef is { } d && d.Reset.Contains(ZoneReset.Counters) ? EmptyCounters : entity.Counters;
        _state = _state with
        {
            Entities = _state.Entities.SetItem(id, entity with { Zone = toZone, Slot = slot, Host = null, Counters = counters }),
        };
        return fromZone;
    }

    private void RemoveFromZone(EntityId id, Entity entity)
    {
        if (!_state.Zones.TryGetValue(entity.Zone, out var list))
        {
            return;
        }

        var def = ZoneDefForConcrete(_game, entity.Zone);
        list = def is { Layout: ZoneLayout.Slots } && entity.Slot is { } s ? list.SetItem(s, null) : list.Remove(id);
        _state = _state with { Zones = _state.Zones.SetItem(entity.Zone, list) };
    }

    private int? InsertIntoZone(ZoneId toZone, EntityId id, Position position, ZoneDef? destDef)
    {
        var list = ZoneList(toZone);
        int? slot = null;
        switch (destDef?.Layout)
        {
            case ZoneLayout.Stack:                                  // index 0 is the top
                list = position == Position.Bottom ? list.Add(id) : list.Insert(0, id);
                break;
            case ZoneLayout.Slots:
                var index = LowestEmptySlot(list) ?? list.Count;
                slot = index;
                list = index < list.Count ? list.SetItem(index, id) : list.Add(id);
                break;
            default:                                                // List (insertion order), and the fallback
                list = position == Position.Top ? list.Insert(0, id) : list.Add(id);
                break;
        }

        _state = _state with { Zones = _state.Zones.SetItem(toZone, list) };
        return slot;
    }

    private static (ImmutableList<EntityId?> List, RngState Rng) FisherYates(ImmutableList<EntityId?> list, RngState rng)
    {
        var array = list.ToArray();
        for (var i = array.Length - 1; i >= 1; i--)
        {
            var (next, j) = Pcg32.NextBelow(rng, (uint)(i + 1));
            rng = next;
            (array[i], array[(int)j]) = (array[(int)j], array[i]);
        }

        return (ImmutableList.CreateRange(array), rng);
    }

    private static Step BindEntities(Frame frame, string? bind, ImmutableArray<EntityId> entities) =>
        bind is { } name
            ? new Done(frame with { Vars = frame.Vars.SetItem(name, new Value(ValueKind.Entities, 0, null, entities, null)) })
            : new Done(frame);

    private PlayerId ResolveWho(PlayerRef? who, Frame frame)
    {
        if (who is null)
        {
            return frame.You ?? throw new InvalidOperationException("A choice has no $you to ask.");
        }

        return new Evaluator(_game, _state).ResolvePlayer(EvalEnv.ForFrame(frame), who)
            ?? throw new InvalidOperationException("A choice's 'who' did not resolve to a seat.");
    }

    // ---- Counter writes ------------------------------------------------------------------

    private void WriteCounter(Holder holder, string counterId, int newValue)
    {
        switch (holder)
        {
            case GameHolder:
                _state = _state with { Globals = _state.Globals.SetItem(counterId, newValue) };
                break;
            case PlayerHolder p:
                var playerState = _state.Players[p.Player];
                _state = _state with
                {
                    Players = _state.Players.SetItem(p.Player, playerState with { Counters = playerState.Counters.SetItem(counterId, newValue) }),
                };
                break;
            case EntityHolder e:
                var entity = _state.Entities[e.Entity];
                _state = _state with
                {
                    Entities = _state.Entities.SetItem(e.Entity, entity with { Counters = entity.Counters.SetItem(counterId, newValue) }),
                };
                break;
        }
    }

    // ---- Flow ----------------------------------------------------------------------------

    private bool AnyEndWhenHolds()
    {
        var evaluator = new Evaluator(_game, _state);
        var env = EvalEnv.ForPlayer(_state.Flow.Active);
        foreach (var condition in _game.Def.Flow.EndWhen)
        {
            if (evaluator.Holds(env, condition))
            {
                return true;
            }
        }

        return false;
    }

    private AdvanceResult Advance()
    {
        var phaseIndex = _game.PhaseIndexById[_state.Flow.Phase];
        var phase = _game.Def.Flow.Phases[phaseIndex];

        switch (_state.Flow.Stage)
        {
            case FlowStage.Entering:
                if (phase.Turns is null || PhaseEndWhenHolds(phase))
                {
                    BeginExit(phaseIndex);
                }
                else
                {
                    var first = new Evaluator(_game, _state).ResolvePlayer(EvalEnv.ForPlayer(null), phase.Turns.First)
                        ?? throw new InvalidOperationException($"Phase '{phase.Id}' first-turn seat did not resolve.");
                    SetFlow(_state.Flow with
                    {
                        Stage = FlowStage.Turns,
                        Active = first,
                        Turn = 0,
                        TurnOpen = false,
                        MainActionDone = false,
                        Skips = 0,
                    });
                }

                return AdvanceResult.Continue;

            case FlowStage.Turns:
                return AdvanceTurns(phaseIndex, phase);

            case FlowStage.Exiting:
                Emit("phaseEnded", PhaseField(phase.Id));
                if (phase.Next is null)
                {
                    EndGame();
                    return AdvanceResult.Stop;
                }

                EnterPhase(phase.Next);
                return AdvanceResult.Continue;

            case FlowStage.Ended:
                return AdvanceResult.Stop;

            default:
                throw new NotSupportedException($"Unknown flow stage '{_state.Flow.Stage}'.");
        }
    }

    private AdvanceResult AdvanceTurns(int phaseIndex, PhaseDef phase)
    {
        var flow = _state.Flow;
        var active = flow.Active ?? throw new InvalidOperationException("The Turns stage has no active seat.");

        if (!flow.TurnOpen)
        {
            if (Legal.MainActions(_game, _state, active).IsEmpty)
            {
                Emit("turnSkipped", PlayerField(active));
                var skips = flow.Skips + 1;
                SetFlow(_state.Flow with { Skips = skips });
                if (phase.Turns!.OnNoAction == NoActionPolicy.EndPhase || skips >= _game.Seats.Length)
                {
                    BeginExit(phaseIndex);
                }
                else
                {
                    SetFlow(_state.Flow with { Active = NextSeat(active) });
                }
            }
            else
            {
                SetFlow(flow with { TurnOpen = true, Turn = flow.Turn + 1 });
                Emit("turnBegan", PlayerField(active));
            }

            return AdvanceResult.Continue;
        }

        if (flow.MainActionDone)
        {
            Emit("turnEnded", PlayerField(active));
            SetFlow(_state.Flow with { TurnOpen = false, MainActionDone = false, Skips = 0 });
            if (PhaseEndWhenHolds(phase))
            {
                BeginExit(phaseIndex);
            }
            else
            {
                SetFlow(_state.Flow with { Active = NextSeat(active) });
            }

            return AdvanceResult.Continue;
        }

        _state = _state with { Decision = new Decision(active, DecisionKind.Turn, null, null) };
        return AdvanceResult.Stop;
    }

    private bool PhaseEndWhenHolds(PhaseDef phase) =>
        phase.EndWhen is { } condition && new Evaluator(_game, _state).Holds(EvalEnv.ForPlayer(_state.Flow.Active), condition);

    private void BeginExit(int phaseIndex)
    {
        SetFlow(_state.Flow with { Stage = FlowStage.Exiting, Active = null, TurnOpen = false });
        PushSystemEffects(_game.PhaseExitNodes[phaseIndex]);
    }

    private void EnterPhase(string id)
    {
        var index = _game.PhaseIndexById[id];
        SetFlow(_state.Flow with { Phase = id, Stage = FlowStage.Entering, Round = _state.Flow.Round + 1, Active = null });
        Emit("phaseBegan", PhaseField(id));
        PushSystemEffects(_game.PhaseEnterNodes[index]);
    }

    private void PushSystemEffects(ImmutableArray<int> nodeIds)
    {
        for (var i = nodeIds.Length - 1; i >= 0; i--)
        {
            PushRoot(nodeIds[i], RootKind.System, null, null, EvalEnv.EmptyVars);
        }
    }

    private PlayerId NextSeat(PlayerId seat)
    {
        var index = _game.Seats.IndexOf(seat);
        if (index < 0)
        {
            throw new InvalidOperationException($"Seat '{seat.Value}' is not in the seat order.");
        }

        return _game.Seats[(index + 1) % _game.Seats.Length];
    }

    private void EndGame()
    {
        var scoring = _game.Def.Scoring;
        var sheets = ImmutableSortedDictionary.CreateBuilder<PlayerId, ScoreSheet>(Comparer<PlayerId>.Default);

        foreach (var seat in _game.Seats)
        {
            var evaluator = new Evaluator(_game, _state);
            var env = EvalEnv.ForPlayer(seat);
            var lines = ImmutableSortedDictionary.CreateBuilder<string, int>(StringComparer.Ordinal);
            var total = 0;
            foreach (var line in scoring.Lines)
            {
                var value = evaluator.Eval(env, line.Value);
                lines[line.Id] = value;
                total += value;
            }

            var tiebreakers = scoring.Tiebreakers.Select(t => evaluator.Eval(env, t)).ToImmutableArray();
            sheets[seat] = new ScoreSheet(lines.ToImmutable(), total, tiebreakers);
        }

        var sheetMap = sheets.ToImmutable();

        PlayerId? best = null;
        foreach (var seat in _game.Seats)
        {
            if (best is null || Better(sheetMap[seat], sheetMap[best.Value], scoring.Winner))
            {
                best = seat;
            }
        }

        var winners = _game.Seats
            .Where(seat => best is { } b && RankCompare(sheetMap[seat], sheetMap[b]) == 0)
            .ToImmutableArray();

        _state = _state with
        {
            Result = new GameResult(winners, sheetMap),
            Decision = null,
            Flow = _state.Flow with { Stage = FlowStage.Ended, Active = null },
        };

        Emit("gameEnded");
    }

    private static bool Better(ScoreSheet candidate, ScoreSheet incumbent, WinRule winner)
    {
        var comparison = RankCompare(candidate, incumbent);
        return winner == WinRule.Highest ? comparison > 0 : comparison < 0;
    }

    private static int RankCompare(ScoreSheet left, ScoreSheet right)
    {
        if (left.Total != right.Total)
        {
            return left.Total.CompareTo(right.Total);
        }

        var shared = Math.Min(left.Tiebreakers.Length, right.Tiebreakers.Length);
        for (var i = 0; i < shared; i++)
        {
            if (left.Tiebreakers[i] != right.Tiebreakers[i])
            {
                return left.Tiebreakers[i].CompareTo(right.Tiebreakers[i]);
            }
        }

        return left.Tiebreakers.Length.CompareTo(right.Tiebreakers.Length);
    }

    private void SetFlow(FlowState flow) => _state = _state with { Flow = flow };

    // ---- Events --------------------------------------------------------------------------

    public void Emit(string name) => Emit(name, EvalEnv.EmptyVars);

    private void Emit(string name, ImmutableSortedDictionary<string, Value> fields)
    {
        var e = new GameEvent(name, fields, SeenBy(name, fields));
        _events.Add(e);
        MatchTriggers(name, e);
    }

    /// <summary>Matches an event against every live trigger, against the state as it is right after
    /// the change, queuing a <see cref="PendingTrigger"/> per match in candidate order. The queue is
    /// FIFO, so matches from one event sit together and before a later event's.
    /// docs/engine-design/06-core-loop.md, "Emit and trigger matching".</summary>
    private void MatchTriggers(string name, GameEvent e)
    {
        var hasRules = _game.RuleTriggers.TryGetValue(name, out var rules);
        var hasEntities = _game.EntityTriggers.TryGetValue(name, out var byDef);
        if (!hasRules && !hasEntities)
        {
            return;                                    // the common case: nothing listens on this event
        }

        var evaluator = new Evaluator(_game, _state);
        var eventVars = EventVars(e);

        // 1. Game rules, in definition order (Source and Controller null).
        if (hasRules)
        {
            foreach (var reference in rules)
            {
                var rule = _game.Def.Rules[reference.AbilityIndex];
                var env = new EvalEnv(null, null, null, eventVars);
                if (evaluator.MatchesEventFilter(env, rule.Where, e) && (rule.If is null || evaluator.Holds(env, rule.If)))
                {
                    _state = _state with { Triggers = _state.Triggers.Add(new PendingTrigger(null, null, reference.Node, e)) };
                }
            }
        }

        // 2 & 3. Entities in active zones: shared zones, then each seat's own zones from Flow.Active.
        if (byDef is not null)
        {
            foreach (var (entityId, controller) in CandidateEntities())
            {
                if (!_state.Entities.TryGetValue(entityId, out var instance) || !byDef.TryGetValue(instance.Def, out var refs))
                {
                    continue;
                }

                foreach (var reference in refs)
                {
                    var trigger = (TriggerAbility)_game.Entities[instance.Def].Abilities[reference.AbilityIndex];
                    var env = new EvalEnv(controller, entityId, null, eventVars);
                    if (evaluator.MatchesEventFilter(env, trigger.Where, e) && (trigger.If is null || evaluator.Holds(env, trigger.If)))
                    {
                        _state = _state with { Triggers = _state.Triggers.Add(new PendingTrigger(entityId, controller, reference.Node, e)) };
                    }
                }
            }
        }
    }

    /// <summary>Entities in active zones, in candidate order: each shared active zone in definition
    /// order (controller null), then each seat starting at <c>Flow.Active</c> in seat order, each of
    /// that seat's active per-player zones in definition order (controller the seat). Entities within a
    /// zone are in zone order. docs/engine-design/06-core-loop.md, "Candidates".</summary>
    private IEnumerable<(EntityId Entity, PlayerId? Controller)> CandidateEntities()
    {
        foreach (var zoneDef in _game.Def.Zones)
        {
            if (zoneDef is { Active: true, Per: ZoneOwnership.Shared })
            {
                foreach (var entity in ZoneContents(new ZoneId(zoneDef.Id)))
                {
                    yield return (entity, null);
                }
            }
        }

        foreach (var seat in SeatsFromActive())
        {
            foreach (var zoneDef in _game.Def.Zones)
            {
                if (zoneDef is { Active: true, Per: ZoneOwnership.Player })
                {
                    foreach (var entity in ZoneContents(new ZoneId($"{zoneDef.Id}:{seat.Value}")))
                    {
                        yield return (entity, seat);
                    }
                }
            }
        }
    }

    private IEnumerable<EntityId> ZoneContents(ZoneId zone)
    {
        foreach (var slot in ZoneList(zone))
        {
            if (slot is { } id)
            {
                yield return id;
            }
        }
    }

    private IEnumerable<PlayerId> SeatsFromActive()
    {
        var start = _state.Flow.Active is { } active ? _game.Seats.IndexOf(active) : 0;
        if (start < 0)
        {
            start = 0;
        }

        for (var k = 0; k < _game.Seats.Length; k++)
        {
            yield return _game.Seats[(start + k) % _game.Seats.Length];
        }
    }

    private ImmutableArray<PlayerId> SeenBy(string name, ImmutableSortedDictionary<string, Value> fields) =>
        ViewBuilder.SeenBy(_game, _state, name, fields);

    private void EmitActionTaken(PlayerId player, string actionType) =>
        Emit("actionTaken", Fields(("player", PlayerValue(player)), ("action", TextValue(actionType))));

    private void EmitChoiceForced(PlayerId player, string pick) =>
        Emit("choiceForced", Fields(("player", PlayerValue(player)), ("pick", TextValue(pick))));

    private void EmitFizzle(string op, string reason) =>
        Emit("fizzled", Fields(("op", TextValue(op)), ("reason", TextValue(reason))));

    private void EmitCounterChanged(Holder holder, string counterId, int delta, int value)
    {
        var fields = ImmutableSortedDictionary.CreateBuilder<string, Value>(StringComparer.Ordinal);
        switch (holder)
        {
            case PlayerHolder p:
                fields["player"] = PlayerValue(p.Player);
                break;
            case EntityHolder e:
                fields["entity"] = new Value(ValueKind.Entities, 0, null, [e.Entity], null);
                break;
            // GameHolder: neither holder field, which means game scope.
        }

        fields["counter"] = CounterValue(counterId);
        fields["delta"] = NumberValue(delta);
        fields["value"] = NumberValue(value);
        Emit("counterChanged", fields.ToImmutable());
    }

    private static ImmutableSortedDictionary<string, Value> Fields(params (string Key, Value Value)[] pairs)
    {
        var fields = ImmutableSortedDictionary.CreateBuilder<string, Value>(StringComparer.Ordinal);
        foreach (var (key, value) in pairs)
        {
            fields[key] = value;
        }

        return fields.ToImmutable();
    }

    private static ImmutableSortedDictionary<string, Value> PlayerField(PlayerId player) => Fields(("player", PlayerValue(player)));

    private static ImmutableSortedDictionary<string, Value> PhaseField(string phase) => Fields(("phase", TextValue(phase)));

    private static Value PlayerValue(PlayerId player) => new(ValueKind.Player, 0, player.Value, ImmutableArray<EntityId>.Empty, null);

    private static Value TextValue(string text) => new(ValueKind.Text, 0, text, ImmutableArray<EntityId>.Empty, null);

    private static Value CounterValue(string counter) => new(ValueKind.Counter, 0, counter, ImmutableArray<EntityId>.Empty, null);

    private static Value NumberValue(int number) => new(ValueKind.Number, number, null, ImmutableArray<EntityId>.Empty, null);

    private static Value ZoneValue(ZoneId zone) => new(ValueKind.Zone, 0, zone.Value, ImmutableArray<EntityId>.Empty, null);

    private static Value EntitiesValue(EntityId entity) => new(ValueKind.Entities, 0, null, [entity], null);

    private void EmitEntityMoved(EntityId entity, ZoneId from, ZoneId to) =>
        Emit("entityMoved", Fields(("entity", EntitiesValue(entity)), ("from", ZoneValue(from)), ("to", ZoneValue(to))));

    private void EmitEntityAttached(EntityId entity, EntityId host, ZoneId from, ZoneId to) =>
        Emit("entityAttached", Fields(("entity", EntitiesValue(entity)), ("host", EntitiesValue(host)), ("from", ZoneValue(from)), ("to", ZoneValue(to))));

    private void EmitZoneShuffled(ZoneId zone) => Emit("zoneShuffled", Fields(("zone", ZoneValue(zone))));

    private void EmitRolled(int sides, int value) => Emit("rolled", Fields(("sides", NumberValue(sides)), ("value", NumberValue(value))));

    private void EmitRevealed(ImmutableArray<EntityId> entities, PlayerId? to)
    {
        var fields = ImmutableSortedDictionary.CreateBuilder<string, Value>(StringComparer.Ordinal);
        fields["entities"] = new Value(ValueKind.Entities, 0, null, entities, null);
        if (to is { } seat)
        {
            fields["player"] = PlayerValue(seat);
        }

        Emit("revealed", fields.ToImmutable());
    }

    private void EmitAbilityInvoked(EntityId entity, string ability, PlayerId? player)
    {
        var fields = ImmutableSortedDictionary.CreateBuilder<string, Value>(StringComparer.Ordinal);
        fields["entity"] = EntitiesValue(entity);
        fields["ability"] = TextValue(ability);
        if (player is { } p)
        {
            fields["player"] = PlayerValue(p);
        }

        Emit("abilityInvoked", fields.ToImmutable());
    }
}
