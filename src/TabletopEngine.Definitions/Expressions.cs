using System.Collections.Immutable;

namespace TabletopEngine.Definitions;

public enum ArithOp { Add, Sub, Mul, Div, Min, Max }

/// <summary>Produces an integer. Custom-converted: a bare JSON number is a ConstExpr; a JSON
/// object is read by its head key.</summary>
public abstract record Expr;

public sealed record ConstExpr(int Value) : Expr;
public sealed record VarExpr(string Name) : Expr;
public sealed record CountExpr(Target Of) : Expr;
public sealed record CounterExpr(string Counter, HolderRef Of) : Expr;
public sealed record CounterSumExpr(string Group, HolderRef Of) : Expr;
public sealed record CounterTypesExpr(string Group, HolderRef Of, int Min) : Expr;
public sealed record SumExpr(Target Over, Expr Each) : Expr;
public sealed record GroupsExpr(Target Over, string By, int Min) : Expr;

/// <summary>The number of connected components of the <paramref name="Over"/> cells, over the
/// <paramref name="Via"/> adjacency table (two members are in one component iff linked by a path of
/// member-to-member adjacency), whose size is at least <paramref name="Min"/>. The graph analogue of
/// <see cref="GroupsExpr"/>: `groups` partitions by a shared prop value, `components` by connectivity.
/// docs/engine-design/09-spatial-extension.md (Harmonies Fields and Islands).</summary>
public sealed record ComponentsExpr(Target Over, string Via, int Min) : Expr;

/// <summary>The largest component diameter among the connected components of the <paramref name="Over"/>
/// cells over the <paramref name="Via"/> adjacency, measured in CELLS on the longest shortest path,
/// both ends included (so a lone cell is 1, two adjacent cells 2); 0 when there are no members. The
/// "best river" number the Harmonies river rule scores (docs/engine-design/09-spatial-extension.md,
/// §7.1 — the distance-returning follow-up).</summary>
public sealed record DiameterExpr(Target Over, string Via) : Expr;
public sealed record PropExpr(string Prop, EntityRef Of) : Expr;
public sealed record ValueExpr(string Name, EntityRef Of) : Expr;
public sealed record ArithExpr(ArithOp Op, ImmutableArray<Expr> Args) : Expr;
