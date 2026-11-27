using System.Collections.Concurrent;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Routing;
using Koan.AI.Contracts.Sources;
using Koan.Core.Hosting.App;

namespace Koan.AI.Sources;

/// <summary>
/// Fluent runtime source discovery and live selection surface exposed via <see cref="Ai.Sources"/>.
/// </summary>
public sealed class AiSourceSelector
{
    private const int SelectedSourcePriority = 95;
    private readonly ConcurrentDictionary<string, int> _baselinePriorities = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    internal AiSourceSelector()
    {
    }

    /// <summary>
    /// Returns all discovered AI endpoints merged from <see cref="IAiEndpointCatalog"/> and
    /// <see cref="IAiSourceRegistry"/> (including <see cref="AiEndpointState.Unauthenticated"/>
    /// and <see cref="AiEndpointState.Unavailable"/> endpoints).
    /// </summary>
    public IReadOnlyList<AiEndpointDescriptor> All()
    {
        var services = AppHost.Current;
        if (services is null)
        {
            return [];
        }

        var catalog = services.GetService(typeof(IAiEndpointCatalog)) as IAiEndpointCatalog;
        var sourceRegistry = services.GetService(typeof(IAiSourceRegistry)) as IAiSourceRegistry;
        var adapterRegistry = services.GetService(typeof(IAiAdapterRegistry)) as IAiAdapterRegistry;

        return MergeEndpoints(catalog, sourceRegistry, adapterRegistry);
    }

    /// <summary>
    /// Selects a functional AI source globally (elevating its priority to 95 while restoring any
    /// previously selected source to its baseline priority) or for a specific capability.
    /// </summary>
    public void Select(string sourceId, string? capability = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);

        var catalog = AppHost.GetRequiredService<IAiEndpointCatalog>("AI source selection");
        var sourceRegistry = AppHost.GetRequiredService<IAiSourceRegistry>("AI source selection");
        var sourceControl = AppHost.GetRequiredService<IAiSourceControl>("AI source selection");
        var adapterRegistry = AppHost.Current?.GetService(typeof(IAiAdapterRegistry)) as IAiAdapterRegistry;

        var trimmedId = sourceId.Trim();
        var descriptor = catalog.Get(trimmedId);
        if (descriptor is not null && descriptor.State != AiEndpointState.Functional)
        {
            var hint = string.IsNullOrWhiteSpace(descriptor.SetupHint)
                ? string.Empty
                : $" Setup hint: {descriptor.SetupHint}";
            throw new InvalidOperationException(
                $"AI source '{descriptor.Id}' is {descriptor.State} and cannot be selected.{hint}");
        }

        var source = sourceRegistry.GetSource(trimmedId);
        if (source is null)
        {
            if (descriptor is null)
            {
                throw new InvalidOperationException($"AI source '{trimmedId}' is not registered.");
            }

            var hint = string.IsNullOrWhiteSpace(descriptor.SetupHint)
                ? string.Empty
                : $" Setup hint: {descriptor.SetupHint}";
            throw new InvalidOperationException(
                $"AI source '{trimmedId}' has no routable source definition.{hint}");
        }

        if (!source.IsEnabled)
        {
            var hint = string.IsNullOrWhiteSpace(descriptor?.SetupHint)
                ? string.Empty
                : $" Setup hint: {descriptor.SetupHint}";
            throw new InvalidOperationException(
                $"AI source '{source.Name}' is disabled and cannot be selected.{hint}");
        }

        if (!string.IsNullOrWhiteSpace(capability))
        {
            var trimmedCapability = capability.Trim();
            var normalizedCapability = AiCapabilityAliases.Normalize(trimmedCapability);
            if (!SupportsCapability(source, descriptor, adapterRegistry, trimmedCapability))
            {
                var usable = GetUsableSourcesForCapability(catalog, sourceRegistry, adapterRegistry, trimmedCapability);
                var usableText = usable.Count == 0 ? "(none)" : string.Join(", ", usable);
                throw new InvalidOperationException(
                    $"AI source '{source.Name}' does not support capability '{normalizedCapability}'. " +
                    $"Usable sources for '{normalizedCapability}': {usableText}.");
            }

            catalog.SetSelectedSource(source.Name, normalizedCapability);
            return;
        }

        lock (_gate)
        {
            var previousId = catalog.SelectedSourceId;
            if (!string.IsNullOrWhiteSpace(previousId) &&
                !string.Equals(previousId, source.Name, StringComparison.OrdinalIgnoreCase))
            {
                RestoreBaselinePriority(previousId, catalog, sourceRegistry, sourceControl);
            }

            _baselinePriorities.TryAdd(source.Name, descriptor?.BaselinePriority ?? source.Priority);
            sourceControl.Apply(source with { Priority = SelectedSourcePriority });
            catalog.SetSelectedSource(source.Name, capability: null);
        }
    }

    /// <summary>
    /// Restores any runtime-selected source back to its baseline priority and clears all runtime selections.
    /// </summary>
    public void Reset()
    {
        var services = AppHost.Current;
        if (services is null)
        {
            return;
        }

        var catalog = services.GetService(typeof(IAiEndpointCatalog)) as IAiEndpointCatalog;
        var sourceRegistry = services.GetService(typeof(IAiSourceRegistry)) as IAiSourceRegistry;
        var sourceControl = services.GetService(typeof(IAiSourceControl)) as IAiSourceControl;
        if (catalog is null)
        {
            return;
        }

        lock (_gate)
        {
            var previousId = catalog.SelectedSourceId;
            if (!string.IsNullOrWhiteSpace(previousId) &&
                sourceRegistry is not null &&
                sourceControl is not null)
            {
                RestoreBaselinePriority(previousId, catalog, sourceRegistry, sourceControl);
            }

            catalog.ClearSelections();
        }
    }

    /// <summary>
    /// Returns the runtime-selected source identifier for a capability (or global selection if null).
    /// </summary>
    public string? Active(string? capability = null)
    {
        var catalog = AppHost.Current?.GetService(typeof(IAiEndpointCatalog)) as IAiEndpointCatalog;
        return catalog?.GetSelectedSource(capability);
    }

    internal static IReadOnlyList<AiEndpointDescriptor> MergeEndpoints(
        IAiEndpointCatalog? catalog,
        IAiSourceRegistry? sourceRegistry,
        IAiAdapterRegistry? adapterRegistry)
    {
        var byId = new Dictionary<string, AiEndpointDescriptor>(StringComparer.OrdinalIgnoreCase);

        if (catalog is not null)
        {
            foreach (var endpoint in catalog.GetAll())
            {
                byId[endpoint.Id] = endpoint;
            }
        }

        if (sourceRegistry is not null)
        {
            foreach (var source in sourceRegistry.GetAllSources())
            {
                if (byId.ContainsKey(source.Name))
                {
                    continue;
                }

                var adapter = adapterRegistry?.Get(source.Provider);
                var capabilities = CollectCapabilities(source, adapter);

                byId[source.Name] = new AiEndpointDescriptor(
                    Id: source.Name,
                    Name: source.Name,
                    ProviderFamily: source.Provider,
                    Transport: ResolveTransport(source.Provider),
                    State: source.IsEnabled ? AiEndpointState.Functional : AiEndpointState.Unavailable,
                    Version: null,
                    Capabilities: capabilities,
                    BaselinePriority: source.Priority);
            }
        }

        return byId.Values
            .OrderByDescending(static e => e.BaselinePriority)
            .ThenBy(static e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    internal static bool SupportsCapability(
        AiSourceDefinition source,
        AiEndpointDescriptor? descriptor,
        IAiAdapterRegistry? adapterRegistry,
        string capability)
    {
        if (string.IsNullOrWhiteSpace(capability))
        {
            return true;
        }

        var aliases = ExpandCapabilityAliases(capability);

        foreach (var alias in aliases)
        {
            if (source.Capabilities.ContainsKey(alias))
            {
                return true;
            }

            if (source.Members.Any(member => source.GetEffectiveCapabilities(member).ContainsKey(alias)))
            {
                return true;
            }

            if (descriptor?.Capabilities.Any(c => string.Equals(c, alias, StringComparison.OrdinalIgnoreCase)) == true)
            {
                return true;
            }
        }

        var adapter = adapterRegistry?.Get(source.Provider);
        if (adapter is not null)
        {
            if (adapter.Capabilities.Count == 0)
            {
                return true;
            }

            foreach (var alias in aliases)
            {
                if (adapter.HasCapability(alias))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private void RestoreBaselinePriority(
        string sourceId,
        IAiEndpointCatalog catalog,
        IAiSourceRegistry sourceRegistry,
        IAiSourceControl sourceControl)
    {
        var previousSource = sourceRegistry.GetSource(sourceId);
        if (previousSource is null)
        {
            return;
        }

        var baseline = catalog.Get(sourceId)?.BaselinePriority
            ?? (_baselinePriorities.TryGetValue(sourceId, out var recorded) ? recorded : 50);

        if (previousSource.Priority != baseline)
        {
            sourceControl.Apply(previousSource with { Priority = baseline });
        }
    }

    private static string[] ExpandCapabilityAliases(string capability)
        => AiCapabilityAliases.ExpandAliases(capability);

    private static IReadOnlyList<string> GetUsableSourcesForCapability(
        IAiEndpointCatalog catalog,
        IAiSourceRegistry sourceRegistry,
        IAiAdapterRegistry? adapterRegistry,
        string capability)
        => sourceRegistry.GetAllSources()
            .Where(s =>
            {
                if (!s.IsEnabled)
                {
                    return false;
                }

                var ep = catalog.Get(s.Name);
                if (ep is not null && ep.State != AiEndpointState.Functional)
                {
                    return false;
                }

                return SupportsCapability(s, ep, adapterRegistry, capability);
            })
            .OrderByDescending(static s => s.Priority)
            .ThenBy(static s => s.Name, StringComparer.OrdinalIgnoreCase)
            .Select(static s => s.Name)
            .ToArray();

    private static IReadOnlyCollection<string> CollectCapabilities(
        AiSourceDefinition source,
        Contracts.Adapters.IAiAdapter? adapter)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var cap in source.Capabilities.Keys)
        {
            set.Add(AiEndpointCatalog.NormalizeCapabilityKey(cap));
        }

        foreach (var member in source.Members)
        {
            if (member.Capabilities is null)
            {
                continue;
            }

            foreach (var cap in member.Capabilities.Keys)
            {
                set.Add(AiEndpointCatalog.NormalizeCapabilityKey(cap));
            }
        }

        if (adapter is not null)
        {
            foreach (var cap in adapter.Capabilities)
            {
                set.Add(AiEndpointCatalog.NormalizeCapabilityKey(cap));
            }
        }

        return set.OrderBy(static c => c, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string ResolveTransport(string provider)
        => provider.EndsWith("-cli", StringComparison.OrdinalIgnoreCase)
            ? "cli"
            : provider.Equals("inmemory-ai", StringComparison.OrdinalIgnoreCase)
                ? "inmemory"
                : provider.Equals("onnx", StringComparison.OrdinalIgnoreCase)
                    ? "local-onnx"
                    : "http";
}
