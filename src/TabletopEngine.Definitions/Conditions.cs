using System.Collections.Immutable;

namespace TabletopEngine.Definitions;

/// <summary>Produces a boolean. Custom-converted, by head key.</summary>
public abstract record Condition;

public sealed record AllCond(ImmutableArray<Condition> Of) : Condition;
public sealed record AnyCond(ImmutableArray<Condition> Of) : Condition;
public sealed record NotCond(Condition Of) : Condition;
public sealed record CompareCond(CompareOp Op, Expr Left, Expr Right) : Condition;
public sealed record ExistsCond(Target Of) : Condition;
public sealed record HoldsCond(string Name, EntityRef Of, PlayerRef? For) : Condition;
public sealed record CanPayCond(EntityRef For, PlayerRef? Payer, Discount? Discount) : Condition;
public sealed record SamePlayerCond(PlayerRef A, PlayerRef B) : Condition;
