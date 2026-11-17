using System.Collections;
using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace TabletopEngine.Core.Tests;

/// <summary>Walks the type graph reachable from GameState and fails if it finds a mutable
/// collection or a settable (non-init) property anywhere in it. docs/engine-design/07-build-order.md
/// slice 1: "A reflection test finds no mutable collection or settable property in the state
/// graph."</summary>
public class StateImmutabilityTests
{
    private static readonly Type[] AllowedCollectionShapes =
    [
        typeof(ImmutableArray<>),
        typeof(ImmutableList<>),
        typeof(ImmutableSortedDictionary<,>),
    ];

    [Fact]
    public void StateGraphHasNoMutableCollectionOrSettableProperty()
    {
        var visited = new HashSet<Type>();
        var failures = new List<string>();

        Check(typeof(GameState), visited, failures);

        Assert.True(failures.Count == 0, Environment.NewLine + string.Join(Environment.NewLine, failures));
    }

    private static void Check(Type type, HashSet<Type> visited, List<string> failures)
    {
        if (!visited.Add(type))
        {
            return;
        }

        if (type.IsPrimitive || type == typeof(string) || type == typeof(decimal))
        {
            return;
        }

        if (type.IsEnum)
        {
            return;
        }

        var nullableInner = Nullable.GetUnderlyingType(type);
        if (nullableInner is not null)
        {
            Check(nullableInner, visited, failures);
            return;
        }

        if (type.IsGenericType && AllowedCollectionShapes.Contains(type.GetGenericTypeDefinition()))
        {
            foreach (var argument in type.GetGenericArguments())
            {
                Check(argument, visited, failures);
            }

            return;
        }

        if (type.IsArray || (typeof(IEnumerable).IsAssignableFrom(type) && type != typeof(string)))
        {
            failures.Add($"{type} is a collection that is not ImmutableArray<T>, ImmutableList<T> or ImmutableSortedDictionary<K,V>.");
            return;
        }

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.SetMethod is { } setMethod && !IsInitOnly(setMethod))
            {
                failures.Add($"{type}.{property.Name} has a public, non-init setter.");
            }

            Check(property.PropertyType, visited, failures);
        }
    }

    private static bool IsInitOnly(MethodInfo setMethod) =>
        setMethod.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit));
}
