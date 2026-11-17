namespace TabletopEngine.Definitions;

/// <summary>Keyed on "type": named | trigger | costModifier | action.</summary>
public abstract record Ability;

public sealed record NamedAbility(string Name, Effect Effect) : Ability;

public sealed record TriggerAbility(string On, EventFilter? Where, Condition? If, Effect Effect) : Ability;

public sealed record CostModifierAbility(
    string Id,
    CostChange Change,
    string? Group,
    Target? AppliesTo,
    Condition? Require,
    Price? Price,
    Effect? OnUse) : Ability;

public sealed record ActionAbility(ActionDef Action) : Ability;
