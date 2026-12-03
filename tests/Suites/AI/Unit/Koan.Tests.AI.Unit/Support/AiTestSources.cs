using Koan.AI;
using Koan.AI.Catalog;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Options;
using Koan.AI.Initialization;
using Koan.AI.Routing;
using Koan.Core.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Koan.Tests.AI.Unit.Support;

/// <summary>
/// The AI layer's sources for a spec without a host: each added adapter is a slot on its own node in a graph, and the
/// election record says which source serves each verb. <see cref="Compose"/> builds the same thing through the real
/// compose step instead.
/// </summary>
internal sealed class AiTestSources
{
    private readonly Dictionary<AiVerb, AiElected> _records = new();

    public AdapterGraph Graph { get; } = new(TimeProvider.System);

    public AiElection Election { get; } = new();

    /// <summary>Adds <paramref name="adapter"/> as a composed source: a node, at <paramref name="route"/> when given,
    /// with its slot.</summary>
    public void Add(IAiProvider adapter, string? route = null)
    {
        var node = Graph.Declare(new NodeDeclaration(AiSourceSlot.NodeId(adapter.Id), "ai") { Route = route });
        AiSourceSlot.Attach(node, adapter, new AiModelCatalog(adapter, Graph.Time));
    }

    /// <summary>A local profile with <paramref name="priority"/> and a default model per verb.</summary>
    public static AiProfile Profile(int priority, params (AiVerb Verb, string Model)[] models)
        => new()
        {
            Transport = AiTransport.Local,
            Priority = priority,
            DefaultModels = models.ToDictionary(static each => each.Verb, static each => each.Model)
        };

    /// <summary>Records <paramref name="source"/> as the source that serves <paramref name="verb"/>.</summary>
    public AiTestSources Elect(AiVerb verb, string source)
    {
        _records[verb] = new AiElected(verb, source, "configured", "chosen by the spec", null);
        Election.Compose(_records.Values);
        return this;
    }

    /// <summary>
    /// Writes the record a spec that wires sources by hand expects: per verb, the highest-priority added source whose
    /// adapter carries the verb. <see cref="Elect"/> names one verb's source over it.
    /// </summary>
    public void ElectByPriority()
    {
        foreach (var (verb, contract) in AiSourceComposition.Verbs)
        {
            var source = AiSourceSlot.All(Graph)
                .Where(slot => contract.IsInstanceOfType(slot.Provider))
                .OrderByDescending(static slot => slot.Profile.Priority)
                .ThenBy(static slot => slot.Provider.Id, StringComparer.OrdinalIgnoreCase)
                .Select(static slot => slot.Provider.Id)
                .FirstOrDefault();
            if (source is not null) _records[verb] = new AiElected(verb, source, "configured", "chosen by the spec", null);
        }

        Election.Compose(_records.Values);
    }

    /// <summary>
    /// A service provider whose AI layer the real compose step built from <paramref name="adapters"/> and
    /// <paramref name="settings"/>: slots on the graph and the election record.
    /// </summary>
    public static async Task<ServiceProvider> Compose(
        IEnumerable<IAiProvider> adapters,
        IReadOnlyDictionary<string, string?>? settings = null,
        Action<IServiceCollection>? configure = null,
        CancellationToken ct = default)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings ?? new Dictionary<string, string?>()).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        services.AddSingleton(new AdapterGraph(TimeProvider.System, configuration: configuration));
        services.AddAi();
        services.AddSingleton<IOptions<AiOptions>>(Options.Create(new AiOptions { AutoDiscoveryEnabled = false }));
        foreach (var adapter in adapters) services.AddSingleton(adapter);
        services.TryAddSingleton<AiSourceComposition>();
        configure?.Invoke(services);

        var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<AiSourceComposition>().Compose(ct);

        // A started host runs every node; here each source's node runs once so its status is what start would show.
        foreach (var slot in AiSourceSlot.All(provider.GetRequiredService<AdapterGraph>()))
        {
            try
            {
                await slot.Node.Ready(ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // A source that cannot serve keeps its node's status; specs read it.
            }
        }

        return provider;
    }
}
