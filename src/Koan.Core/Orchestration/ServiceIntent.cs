namespace Koan.Core.Orchestration;

/// <summary>
/// An explicit connection intent, such as <c>zen-garden://weaviate</c>: a route that names where a service must be
/// placed rather than where it is. The host's graph resolves it at reach, through
/// <see cref="Abstractions.IServiceDiscoveryCoordinator.ResolveServiceIntent"/>, beside the literal <c>auto</c> route.
/// It is required: a node whose intent is not satisfied is misconfigured and never falls back to automatic discovery.
/// </summary>
public static class ServiceIntent
{
    /// <summary>The scheme of an explicit Zen Garden intent.</summary>
    public const string ZenGardenScheme = "zen-garden";

    /// <summary>Whether <paramref name="route"/> is an explicit connection intent.</summary>
    public static bool Is(string? route)
        => !string.IsNullOrWhiteSpace(route)
           && Uri.TryCreate(route.Trim(), UriKind.Absolute, out var uri)
           && string.Equals(uri.Scheme, ZenGardenScheme, StringComparison.OrdinalIgnoreCase);
}
