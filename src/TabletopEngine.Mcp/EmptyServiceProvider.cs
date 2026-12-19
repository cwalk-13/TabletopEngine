namespace TabletopEngine.Mcp;

/// <summary>A service provider that resolves nothing. M0's one tool has no injected dependencies,
/// so the server needs no DI container; this satisfies <c>McpServer.Create</c>'s service-provider
/// parameter without taking a dependency on a DI-container package.</summary>
internal sealed class EmptyServiceProvider : IServiceProvider
{
    public static EmptyServiceProvider Instance { get; } = new();

    public object? GetService(Type serviceType) => null;
}
