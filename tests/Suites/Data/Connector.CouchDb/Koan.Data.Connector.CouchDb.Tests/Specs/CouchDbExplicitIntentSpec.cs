using Koan.Core.Failures;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Connector.CouchDb.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Data.Connector.CouchDb.Tests.Specs;

/// <summary>
/// An explicit <c>zen-garden://</c> endpoint is the source node's own placement: the factory declares it as the node's
/// route for the graph to resolve at reach, names the discovery service, and keeps the intent out of identity parsing.
/// </summary>
public sealed class CouchDbExplicitIntentSpec
{
    private const string Intent = "zen-garden://couchdb";

    [Fact]
    public void An_explicit_intent_is_declared_as_the_route_the_graph_resolves()
    {
        using var services = Services(Intent);
        var factory = new CouchDbAdapterFactory();

        var node = factory.DeclareSource(services, Plan());

        node.Route.Should().Be(Intent);
        node.DiscoveryService.Should().Be(Constants.Provider);
        node.Lifecycle.Should().BeNull("an intent is not an invalid endpoint");
        var route = factory.ResolveRoute(services, "Default");
        route.Unresolved.Should().Be(Intent);
        route.HttpEndpoint.Should().BeNull();
    }

    [Fact]
    public void An_auto_endpoint_stays_unresolved_as_auto()
    {
        using var services = Services("auto");

        var route = new CouchDbAdapterFactory().ResolveRoute(services, "Default");

        route.Unresolved.Should().Be("auto");
    }

    private static ServiceProvider Services(string endpoint)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton(new DataSourceRegistry());
        services.AddSingleton<IOptions<CouchDbOptions>>(Options.Create(new CouchDbOptions { Endpoint = endpoint }));
        return services.BuildServiceProvider();
    }

    private static DataSourcePlan Plan()
        => new("Default", Constants.Provider, StorageLifecycle.Managed, DataSourceAccess.ReadWrite, "default", "default");
}
