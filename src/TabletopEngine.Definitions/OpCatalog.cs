using System.Collections.Immutable;

namespace TabletopEngine.Definitions;

public enum OpGroup { Control, Choice, Change }

public enum RefKind { None, Counter, CounterGroup, Zone, Procedure, Event, Ability, Table, Selector, Variable }

/// <summary>Name -> Refers: a field that names another definition element, for reference
/// validation. Binds: the field introduces a new bound name (e.g. a "bind") rather than
/// referring to an existing one.</summary>
public sealed record OpField(string Name, RefKind Refers, bool Binds);

public sealed record OpInfo(string Name, Type RecordType, OpGroup Group, ImmutableArray<string> Emits, ImmutableArray<OpField> Fields);

/// <summary>The single list of ops: name &lt;-&gt; record type, group, which engine events it
/// can emit, and which fields are references. JSON reading, validation and schema export are
/// all driven from this. docs/engine-design/01-design.md, Interpreter dispatch.</summary>
public static class OpCatalog
{
    public static ImmutableArray<OpInfo> All { get; } = Build();

    public static OpInfo Get(string name) =>
        TryGet(name) ?? throw new KeyNotFoundException($"'{name}' is not a known op.");

    public static OpInfo? TryGet(string name)
    {
        foreach (var info in All)
        {
            if (info.Name == name)
            {
                return info;
            }
        }

        return null;
    }

    private static ImmutableArray<OpInfo> Build()
    {
        static OpInfo Op(string name, Type type, OpGroup group, string[] emits, OpField[] fields) =>
            new(name, type, group, [..emits], [..fields]);

        return
        [
            // Control
            Op("seq", typeof(Seq), OpGroup.Control, [], []),
            Op("if", typeof(If), OpGroup.Control, [], []),
            Op("may", typeof(May), OpGroup.Control, [], []),
            Op("forEach", typeof(ForEach), OpGroup.Control, [], [new OpField("bind", RefKind.None, true)]),
            Op("repeat", typeof(Repeat), OpGroup.Control, [], []),
            Op("call", typeof(Call), OpGroup.Control, [], [new OpField("procedure", RefKind.Procedure, false)]),
            Op("invoke", typeof(Invoke), OpGroup.Control, ["abilityInvoked"], [new OpField("ability", RefKind.Ability, false)]),
            Op("let", typeof(Let), OpGroup.Control, [], [new OpField("bind", RefKind.None, true)]),
            Op("settle", typeof(Settle), OpGroup.Control, [], []),

            // Choice
            Op("chooseEntity", typeof(ChooseEntity), OpGroup.Choice, [], [new OpField("bind", RefKind.None, true)]),
            Op("chooseCounter", typeof(ChooseCounter), OpGroup.Choice, [], [new OpField("bind", RefKind.None, true)]),
            Op("chooseNumber", typeof(ChooseNumber), OpGroup.Choice, [], [new OpField("bind", RefKind.None, true)]),
            Op("chooseBranch", typeof(ChooseBranch), OpGroup.Choice, [], []),

            // Change
            Op("gain", typeof(Gain), OpGroup.Change, ["counterChanged"], [new OpField("counter", RefKind.Counter, false)]),
            Op("lose", typeof(Lose), OpGroup.Change, ["counterChanged"], [new OpField("counter", RefKind.Counter, false)]),
            Op("set", typeof(Set), OpGroup.Change, ["counterChanged"], [new OpField("counter", RefKind.Counter, false)]),
            Op("transfer", typeof(Transfer), OpGroup.Change, ["counterChanged"], [new OpField("counter", RefKind.Counter, false)]),
            Op("move", typeof(Move), OpGroup.Change, ["entityMoved"], [new OpField("bind", RefKind.None, true)]),
            Op("attach", typeof(Attach), OpGroup.Change, ["entityAttached"], [new OpField("bind", RefKind.None, true)]),
            Op("shuffle", typeof(Shuffle), OpGroup.Change, ["zoneShuffled"], []),
            Op("refill", typeof(Refill), OpGroup.Change, ["entityMoved"], []),
            Op("reveal", typeof(Reveal), OpGroup.Change, ["revealed"], []),
            Op("roll", typeof(Roll), OpGroup.Change, ["rolled"], [new OpField("bind", RefKind.None, true)]),
            Op("pay", typeof(Pay), OpGroup.Change, ["counterChanged", "entityMoved"], []),
            Op("emit", typeof(Emit), OpGroup.Change, [], [new OpField("event", RefKind.Event, false)]),
        ];
    }
}
