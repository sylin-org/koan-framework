using FirebirdSql.Data.FirebirdClient;
using Koan.Core;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Relational.Orchestration;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.Firebird.Tests.Specs;

/// <summary>
/// Firebird derivation of the explicit DATA-0110 legacy mapping contract (mirroring Postgres/SqlServer).
/// </summary>
public sealed class FirebirdLegacyMappingSpec(FirebirdFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<FirebirdFixture>(fixture, output)
{
    [Fact]
    public async Task Compact_map_reads_queries_and_updates_an_external_table()
    {
        RequireBackingStore();
        await SeedCustomer();
        await using var host = await Boot("Legacy", StorageLifecycle.External, DataSourceAccess.ReadWrite, koan =>
            koan.Data.Source("Legacy").Map<LegacyCustomer>(map => map
                .Container("CUSTOMER")
                .Key(customer => customer.Id).Name("CUSTOMER_NO")
                .Property(customer => customer.DisplayName).Name("DISPLAY_NM")
                .Property(customer => customer.Profile).Object("PROFILE_JSON")));

        using (EntityContext.Source("Legacy"))
        {
            var customer = await LegacyCustomer.Get(7);
            customer!.DisplayName.Should().Be("Ada Lovelace");
            customer.Profile.Language.Should().Be("en");
            (await LegacyCustomer.Query(item => item.DisplayName == "Ada Lovelace")).Should().ContainSingle();
            (await Data<LegacyCustomer, long>.QueryRaw("\"DISPLAY_NM\" = @name", new { name = "Ada Lovelace" }))
                .Should().ContainSingle();

            var conditional = host.Services.GetRequiredService<IDataService>()
                .GetRepository<LegacyCustomer, long>().Should()
                .BeAssignableTo<IConditionalWriteRepository<LegacyCustomer, long>>().Which;
            customer.DisplayName = "Ada, conditionally claimed";
            (await conditional.ConditionalReplace(
                customer,
                Koan.Data.Abstractions.Filtering.LinqFilterCompiler.Compile<LegacyCustomer>(item => item.DisplayName == "Ada Lovelace")))
                .Should().BeTrue();
            customer.DisplayName = "Augusta Ada King";
            customer.Profile.Language = "fr";
            await customer.Save();
        }

        await using var connection = new FbConnection(Fixture.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT \"DISPLAY_NM\", \"PROFILE_JSON\" FROM \"CUSTOMER\" WHERE \"CUSTOMER_NO\" = 7";
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        (await reader.ReadAsync(TestContext.Current.CancellationToken)).Should().BeTrue();
        reader.GetString(0).Should().Be("Augusta Ada King");
        reader.GetString(1).Should().Contain("\"Language\":\"fr\"");
    }

    [Fact]
    public async Task An_explicit_map_refuses_an_ambient_partition()
    {
        RequireBackingStore();
        await SeedCustomer();
        await using var host = await Boot("Legacy", StorageLifecycle.External, DataSourceAccess.ReadWrite, koan =>
            koan.Data.Source("Legacy").Map<LegacyCustomer>(map => map
                .Container("CUSTOMER")
                .Key(customer => customer.Id).Name("CUSTOMER_NO")
                .Property(customer => customer.DisplayName).Name("DISPLAY_NM")
                .Property(customer => customer.Profile).Object("PROFILE_JSON")));

        using (EntityContext.Source("Legacy"))
        {
            (await LegacyCustomer.Get(7))!.DisplayName.Should().Be("Ada Lovelace");
            using (EntityContext.Partition("must-not-alias"))
                (await FluentActions.Invoking(() => LegacyCustomer.Get(7))
                    .Should().ThrowAsync<NotSupportedException>())
                    .Which.Message.Should().Contain("ambient partition");
        }
    }

    [Fact]
    public async Task Read_only_external_map_rejects_before_mutation()
    {
        RequireBackingStore();
        await SeedCustomer();
        await using var host = await Boot("Legacy", StorageLifecycle.External, DataSourceAccess.ReadOnly, koan =>
            koan.Data.Source("Legacy").Map<ReadOnlyCustomer>(map => map
                .Container("CUSTOMER")
                .Key(customer => customer.Id).Name("CUSTOMER_NO")
                .Property(customer => customer.DisplayName).Name("DISPLAY_NM")));

        using (EntityContext.Source("Legacy"))
        {
            var customer = await ReadOnlyCustomer.Get(7);
            customer!.DisplayName = "must not persist";
            await FluentActions.Invoking(() => customer.Save()).Should().ThrowAsync<DataSourcePolicyException>();
        }
        (await Scalar("SELECT \"DISPLAY_NM\" FROM \"CUSTOMER\" WHERE \"CUSTOMER_NO\" = 7")).Should().Be("Ada Lovelace");
    }

    [Fact]
    public async Task Managed_maps_support_object_composite_and_generated_shapes()
    {
        RequireBackingStore();
        await DropIfExists("MAPPED_ENVELOPES");
        await DropIfExists("MAPPED_SITES");
        await DropIfExists("GENERATED_CUSTOMERS");

        await using var host = await Boot("Mapped", StorageLifecycle.Managed, DataSourceAccess.ReadWrite, koan =>
        {
            koan.Data.Source("Mapped").Map<MappedEnvelope>(map => map
                .Container("MAPPED_ENVELOPES").Key(item => item.Id).Name("ID").Object("DATA"));
            koan.Data.Source("Mapped").Map<MappedSite>(map => map
                .Container("MAPPED_SITES")
                .Key(item => item.Id).Parts(parts => parts
                    .Property(key => key.CustomerNo).Name("CUSTOMER_NO")
                    .Property(key => key.SiteNo).Name("SITE_NO"))
                .Property(item => item.DisplayName).Name("DISPLAY_NM"));
            koan.Data.Source("Mapped").Map<GeneratedCustomer>(map => map
                .Container("GENERATED_CUSTOMERS")
                .Key(item => item.Id).Name("ID").Generated()
                .Property(item => item.DisplayName).Name("DISPLAY_NM"));
        });

        using (EntityContext.Source("Mapped"))
        {
            var envelope = await new MappedEnvelope { Value = "whole object" }.Save();
            (await MappedEnvelope.Get(envelope.Id))!.Value.Should().Be("whole object");
            var site = await new MappedSite { Id = new CustomerSiteId(42, 3), DisplayName = "Primary" }.Save();
            (await MappedSite.Get(site.Id))!.DisplayName.Should().Be("Primary");
            var generated = await new GeneratedCustomer { DisplayName = "Generated" }.Save();
            generated.Id.Should().BeGreaterThan(0);
            generated.DisplayName = "Updated";
            await generated.Save();
            (await GeneratedCustomer.Get(generated.Id))!.DisplayName.Should().Be("Updated");
        }
    }

    [Fact]
    public async Task External_mapping_never_creates_a_missing_table()
    {
        RequireBackingStore();
        await DropIfExists("EXTERNAL_MISSING");
        await using var host = await Boot("External", StorageLifecycle.External, DataSourceAccess.ReadWrite, koan =>
            koan.Data.Source("External").Map<ExternalMissing>(map => map
                .Container("EXTERNAL_MISSING")
                .Key(item => item.Id).Name("ID")
                .Property(item => item.Name).Name("NAME")));

        using (EntityContext.Source("External"))
            await FluentActions.Invoking(() => ExternalMissing.Get(1)).Should().ThrowAsync<SchemaMismatchException>();

        Convert.ToInt64(await Scalar("""
            SELECT COUNT(*)
            FROM RDB$RELATIONS
            WHERE TRIM(RDB$RELATION_NAME) = 'EXTERNAL_MISSING'
            """)).Should().Be(0L);
    }

    private Task<IntegrationHost> Boot(
        string source,
        StorageLifecycle lifecycle,
        DataSourceAccess access,
        Action<KoanApplicationBuilder> configure) =>
        KoanIntegrationHost.Configure()
            .WithSettings(new Dictionary<string, string?>(Fixture.SettingsForBoot(), StringComparer.Ordinal)
            {
                [$"Koan:Data:Sources:{source}:Adapter"] = "firebird",
                [$"Koan:Data:Sources:{source}:ConnectionString"] = Fixture.ConnectionString,
                [$"Koan:Data:Sources:{source}:StorageLifecycle"] = lifecycle.ToString(),
                [$"Koan:Data:Sources:{source}:Access"] = access.ToString()
            })
            .ConfigureServices(services => services.AddKoan(configure))
            .Start(TestContext.Current.CancellationToken);

    private async Task SeedCustomer()
    {
        await DropIfExists("CUSTOMER");
        await Execute("""
            CREATE TABLE "CUSTOMER" (
                "CUSTOMER_NO" BIGINT NOT NULL PRIMARY KEY,
                "DISPLAY_NM" VARCHAR(200) NOT NULL,
                "PROFILE_JSON" BLOB SUB_TYPE TEXT NOT NULL
            )
            """);
        await Execute("INSERT INTO \"CUSTOMER\" VALUES (7, 'Ada Lovelace', '{\"Language\":\"en\"}')");
    }

    private async Task DropIfExists(string table)
    {
        FirebirdConnector.ClearPool(Fixture.ConnectionString);
        await Execute($"""
            EXECUTE BLOCK AS BEGIN
                IF (EXISTS(SELECT 1 FROM RDB$RELATIONS WHERE TRIM(RDB$RELATION_NAME) = '{table}')) THEN
                    EXECUTE STATEMENT 'DROP TABLE "{table}"';
            END
            """);
    }

    private async Task Execute(string sql)
    {
        await using var connection = new FbConnection(Fixture.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private async Task<object?> Scalar(string sql)
    {
        await using var connection = new FbConnection(Fixture.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return await command.ExecuteScalarAsync(TestContext.Current.CancellationToken);
    }

    public sealed class LegacyCustomer : Entity<long>
    {
        public string DisplayName { get; set; } = "";
        public Profile Profile { get; set; } = new();
    }
    public sealed class Profile { public string Language { get; set; } = ""; }
    public sealed class ReadOnlyCustomer : Entity<long> { public string DisplayName { get; set; } = ""; }
    public sealed class MappedEnvelope : Entity { public string Value { get; set; } = ""; }
    public readonly record struct CustomerSiteId(long CustomerNo, short SiteNo);
    public sealed class MappedSite : Entity<CustomerSiteId> { public string DisplayName { get; set; } = ""; }
    public sealed class GeneratedCustomer : Entity<long> { public string DisplayName { get; set; } = ""; }
    public sealed class ExternalMissing : Entity<long> { public string Name { get; set; } = ""; }
}
