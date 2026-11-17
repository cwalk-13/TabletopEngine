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
public sealed record PropExpr(string Prop, EntityRef Of) : Expr;
public sealed record ValueExpr(string Name, EntityRef Of) : Expr;
public sealed record ArithExpr(ArithOp Op, ImmutableArray<Expr> Args) : Expr;
