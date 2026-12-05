using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Koan.Aws.Shared;
using Koan.Core;
using Koan.Core.Nodes;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Connector.DynamoDb.Infrastructure;
using Koan.Data.Connector.DynamoDb.Runtime;
using Koan.Data.Core.Naming;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.DynamoDb.Tests.Specs;

/// <summary>
/// Readiness against the real emulator: a managed read-write source provisions its table on first use and the
/// table it creates is ACTIVE with exactly the key schema the adapter validates; an External source never
/// creates anything and refuses a missing table with the schema to create — the shape probe is
/// <c>DescribeTable</c>, never a failed business call.
/// </summary>
public sealed class DynamoDbTableReadinessSpec(AwsEmulatorFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<AwsEmulatorFixture>(fixture, output)
{
    public sealed class ReadinessDoc : Entity
    {
        public string Title { get; set; } = string.Empty;
    }

    [Fact]
    public async Task A_managed_source_provisions_an_active_table_with_the_required_key_schema()
    {
        RequireBackingStore();
        await using var host = await Boot();
        var partition = NewPartition("provision");
        using var lease = Lease(partition);

        var saved = await new ReadinessDoc { Title = "first" }.Save();
        (await ReadinessDoc.Get(saved.Id))!.Title.Should().Be("first");

        var factory = host.Services.GetRequiredService<DynamoDbAdapterFactory>();
        var container = StorageNameGenerator.Compose(
            typeof(ReadinessDoc),
            partition,
            factory.GetNamingCapability(host.Services),
            ((INamingProvider)factory).Names);
        var table = DynamoDbStore.TableName(container, Constants.DefaultTablePrefix);
        using var entry = DynamoDbClients.Open(AwsRoute.Parse(Fixture.ConnectionString));
        var description = (await entry.Client.DescribeTableAsync(
            new DescribeTableRequest { TableName = table }, TestContext.Current.CancellationToken)).Table;

        description.TableStatus.Value.Should().Be(TableStatus.ACTIVE.Value);
        var validate = () => DynamoDbTables.DemandKeyShape(description, table);
        validate.Should().NotThrow();
    }

    [Fact]
    public async Task An_external_source_never_creates_a_table()
    {
        RequireBackingStore();
        var prefix = $"koan_ext_{Guid.CreateVersion7():N}";
        await using var host = await Boot(new Dictionary<string, string?>
        {
            ["Koan:Data:Sources:external:Adapter"] = Constants.Provider,
            ["Koan:Data:Sources:external:ConnectionString"] = Fixture.ConnectionString,
            ["Koan:Data:Sources:external:StorageLifecycle"] = "External",
            ["Koan:Data:Sources:external:DynamoDb:TablePrefix"] = prefix,
        });
        using var lease = Lease(NewPartition("external"));

        Exception? failure = null;
        using (EntityContext.Source("external"))
        {
            try
            {
                await new ReadinessDoc { Title = "refused" }.Save();
            }
            catch (Exception error)
            {
                failure = error;
            }
        }

        failure.Should().NotBeNull("an External source must refuse a missing table instead of creating it");
        Chain(failure!).Should().Contain(message => message.Contains("does not exist", StringComparison.Ordinal));

        using var entry = DynamoDbClients.Open(AwsRoute.Parse(Fixture.ConnectionString));
        (await ListTables(entry.Client)).Should().NotContain(name => name.StartsWith(prefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_refused_provision_in_production_leaves_no_table()
    {
        RequireBackingStore();
        var prefix = $"koan_prod_refused_{Guid.CreateVersion7():N}";
        await using var host = await KoanIntegrationHost.Configure()
            .WithEnvironment("Production")
            .WithSettings(Fixture.SettingsForBoot())
            .WithSetting("Koan:AllowMagicInProduction", "false")
            .WithSetting("Koan:Data:Sources:prod_refused:Adapter", Constants.Provider)
            .WithSetting("Koan:Data:Sources:prod_refused:ConnectionString", Fixture.ConnectionString)
            .WithSetting("Koan:Data:Sources:prod_refused:StorageLifecycle", "Managed")
            .WithSetting("Koan:Data:Sources:prod_refused:DynamoDb:TablePrefix", prefix)
            .ConfigureServices(static services => services.AddKoan())
            .Start(TestContext.Current.CancellationToken);
        using var scope = host.Enter();
        using var lease = Lease(NewPartition("prod-refused"));

        Exception? failure = null;
        using (EntityContext.Source("prod_refused"))
        {
            try
            {
                await new ReadinessDoc { Title = "refused-prod" }.Save();
            }
            catch (Exception error)
            {
                failure = error;
            }
        }

        failure.Should().BeOfType<NodeNotReadyException>();
        failure!.Message.Should().Contain("Production");

        using var entry = DynamoDbClients.Open(AwsRoute.Parse(Fixture.ConnectionString));
        (await ListTables(entry.Client)).Should().NotContain(name => name.StartsWith(prefix, StringComparison.Ordinal));
    }

    private static IEnumerable<string> Chain(Exception error)
    {
        for (var current = error; current is not null; current = current.InnerException)
            yield return current.Message;
    }

    private static async Task<IReadOnlyList<string>> ListTables(IAmazonDynamoDB client)
    {
        var names = new List<string>();
        string? start = null;
        do
        {
            var response = await client.ListTablesAsync(
                new ListTablesRequest { ExclusiveStartTableName = start },
                TestContext.Current.CancellationToken);
            if (response.TableNames is { } page) names.AddRange(page);
            start = string.IsNullOrEmpty(response.LastEvaluatedTableName) ? null : response.LastEvaluatedTableName;
        }
        while (start is not null);

        return names;
    }
}
