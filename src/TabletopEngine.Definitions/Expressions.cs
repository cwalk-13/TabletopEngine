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

/// <summary>One cell of a <see cref="PatternExpr"/> template: a position RELATIVE to the anchor, in
/// axial hex coordinates (<paramref name="Dq"/>, <paramref name="Dr"/>), and the condition the board
/// cell there must satisfy (evaluated with that cell as <c>$it</c>).</summary>
public sealed record PatternCell(int Dq, int Dr, Condition Match);

/// <summary>The number of distinct placements of a fixed hex SHAPE on the board, matched in any of the
/// 6 hex rotations (and, when <paramref name="Reflect"/>, their mirrors). Cells carry axial
/// <c>q</c>/<c>r</c> props; a placement anchors the template at an <paramref name="Over"/> cell, rotates
/// each offset, and requires the board cell at every rotated offset to exist and satisfy its
/// condition. Placements covering the same set of cells are counted once. The geometry (hex rotation)
/// is general; the shape and the per-cell conditions are authored data — the primitive the Harmonies
/// Animal-card Habitats need (docs/engine-design/09-spatial-extension.md, §9).</summary>
public sealed record PatternExpr(Target Over, ImmutableArray<PatternCell> Cells, bool Reflect) : Expr;
public sealed record PropExpr(string Prop, EntityRef Of) : Expr;
public sealed record ValueExpr(string Name, EntityRef Of) : Expr;
public sealed record ArithExpr(ArithOp Op, ImmutableArray<Expr> Args) : Expr;
