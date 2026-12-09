using System.Net;
using Koan.Core.Failures;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Sources;
using Koan.Mongo;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Servers;
using MongoModule = Koan.Mongo.Initialization.MongoModule;

namespace Koan.Data.Connector.Mongo.Tests.Specs.Configuration;

/// <summary>
/// An explicit <c>zen-garden://</c> connection is the source node's own placement: the factory declares it unsanitized as
/// the node's route with the <c>mongo</c> discovery service, a client never opens on an unresolved foreign intent, and
/// the driver's index and namespace conflict codes classify as conflicts through the factory's failure map.
/// </summary>
public sealed class MongoExplicitIntentSpec
{
    private const string Intent = "zen-garden://mongo";

    [Fact]
    public void An_explicit_intent_is_declared_as_the_route_without_credential_sanitisation()
    {
        using var provider = Provider(Intent);

        var node = new MongoAdapterFactory().DeclareSource(provider, Plan());

        node.Route.Should().Be(Intent);
        node.DiscoveryService.Should().Be("mongo");
        node.Dependencies.Should().BeEmpty("an intent is the source's own placement, not the shared auto node's");
        node.Lifecycle.Should().BeNull("an intent is not an unparseable connection string");
    }

    [Fact]
    public async Task A_client_never_opens_on_an_intent_its_own_source_node_has_not_resolved()
    {
        using var provider = Provider("auto");
        var clients = provider.GetRequiredService<IMongoClientProvider>();

        await FluentActions.Invoking(() => clients.Rent("zen-garden://elsewhere", TestContext.Current.CancellationToken).AsTask())
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*explicit intent*");
    }

    [Theory]
    [InlineData(48)]
    [InlineData(68)]
    [InlineData(85)]
    [InlineData(86)]
    public void The_namespace_and_index_conflict_codes_are_conflicts(int code)
    {
        var failure = Command(code);

        var meaning = MongoAdapterFactory.DataFailures.Classify(failure, out var native);

        meaning.Kind.Should().Be(AdapterFailureKind.Conflict);
        native.Should().Be(code.ToString());
    }

    [Fact]
    public void An_unlisted_command_code_is_not_a_conflict()
    {
        MongoAdapterFactory.DataFailures.Classify(Command(2), out _).Kind.Should().NotBe(AdapterFailureKind.Conflict);
    }

    private static MongoCommandException Command(int code)
        => new(
            new ConnectionId(new ServerId(new ClusterId(1), new DnsEndPoint("localhost", 27017))),
            "command failed",
            new BsonDocument("create", "x"),
            new BsonDocument { { "ok", 0 }, { "code", code } });

    private static ServiceProvider Provider(string connection)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Mongo"] = connection })
            .Build());
        services.AddSingleton(new DataSourceRegistry());
        new MongoModule().Register(services);
        new Initialization.MongoModule().Register(services);
        return services.BuildServiceProvider();
    }

    private static DataSourcePlan Plan()
        => new("Default", "mongo", StorageLifecycle.Managed, DataSourceAccess.ReadWrite, "default", "default");
}
