using Koan.Core;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Relational.Orchestration;
using Koan.Testing.Integration;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.SqlServer.Tests.Specs;

public sealed class SqlServerLegacyMappingSpec(SqlServerFixture fixture)
{
    [Fact]
    public async Task Compact_map_reads_queries_and_updates_an_external_table()
    {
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
            (await Data<LegacyCustomer, long>.QueryRaw(
                "[DISPLAY_NM] = @name", new { name = "Ada Lovelace" })).Should().ContainSingle();

            var conditional = host.Services.GetRequiredService<IDataService>()
                .GetRepository<LegacyCustomer, long>().Should()
                .BeAssignableTo<IConditionalWriteRepository<LegacyCustomer, long>>().Which;
            customer.DisplayName = "Ada, conditionally claimed";
            (await conditional.ConditionalReplace(customer, Koan.Data.Abstractions.Filtering.LinqFilterCompiler.Compile<LegacyCustomer>(item => item.DisplayName == "Ada Lovelace"))).Should().BeTrue();
            customer.DisplayName = "Augusta Ada King";
            customer.Profile.Language = "fr";
            await customer.Save();
        }

        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(
            "SELECT [DISPLAY_NM], [PROFILE_JSON] FROM [dbo].[CUSTOMER] WHERE [CUSTOMER_NO] = 7", connection);
        await using var reader = await command.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue();
        reader.GetString(0).Should().Be("Augusta Ada King");
        reader.GetString(1).Should().Contain("\"Language\":\"fr\"");
    }

    [Fact]
    public async Task Nested_paths_preserve_unmapped_external_values()
    {
        await Execute("""
            DROP TABLE IF EXISTS [dbo].[CUSTOMER_PATHS];
            CREATE TABLE [dbo].[CUSTOMER_PATHS] ([CUSTOMER_NO] bigint PRIMARY KEY, [NAME_DATA] nvarchar(max) NOT NULL);
            INSERT INTO [dbo].[CUSTOMER_PATHS] VALUES (9, N'{"full":"Grace Hopper","first":"Grace","legacy":"preserve-me"}');
            """);
        await using var host = await Boot("Legacy", StorageLifecycle.External, DataSourceAccess.ReadWrite, koan =>
            koan.Data.Source("Legacy").Map<PathCustomer>(map => map
                .Container("CUSTOMER_PATHS")
                .Key(customer => customer.Id).Name("CUSTOMER_NO")
                .Property(customer => customer.Full).Path("NAME_DATA", "full")
                .Property(customer => customer.First).Path("NAME_DATA", "first")));

        using (EntityContext.Source("Legacy"))
        {
            var customer = await PathCustomer.Get(9);
            customer!.Full = "Rear Admiral Grace Hopper";
            await customer.Save();
        }

        var json = (string)(await Scalar("SELECT [NAME_DATA] FROM [dbo].[CUSTOMER_PATHS] WHERE [CUSTOMER_NO] = 9"))!;
        json.Should().Contain("Rear Admiral Grace Hopper");
        json.Should().Contain("preserve-me");
    }

    [Fact]
    public async Task Read_only_external_map_rejects_before_mutation()
    {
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
            await FluentActions.Invoking(async () => await customer.Save()).Should().ThrowAsync<DataSourcePolicyException>();
        }
        (await Scalar("SELECT [DISPLAY_NM] FROM [dbo].[CUSTOMER] WHERE [CUSTOMER_NO] = 7")).Should().Be("Ada Lovelace");
    }

    [Fact]
    public async Task External_mapping_never_creates_a_missing_table()
    {
        await Execute("DROP TABLE IF EXISTS [dbo].[EXTERNAL_MISSING]");
        await using var host = await Boot("External", StorageLifecycle.External, DataSourceAccess.ReadWrite, koan =>
            koan.Data.Source("External").Map<ExternalMissing>(map => map
                .Container("EXTERNAL_MISSING")
                .Key(item => item.Id).Name("ID")
                .Property(item => item.Name).Name("NAME")));

        using (EntityContext.Source("External"))
            await FluentActions.Invoking(() => ExternalMissing.Get(1)).Should().ThrowAsync<SchemaMismatchException>();
        (await Scalar("SELECT OBJECT_ID(N'[dbo].[EXTERNAL_MISSING]', N'U')")).Should().Be(DBNull.Value);
    }

    private Task<IntegrationHost> Boot(
        string source,
        StorageLifecycle lifecycle,
        DataSourceAccess access,
        Action<KoanApplicationBuilder> configure) =>
        KoanIntegrationHost.Configure()
            .WithSettings(Settings(source, lifecycle, access))
            .ConfigureServices(services => services.AddKoan(configure))
            .Start(TestContext.Current.CancellationToken);

    private async Task SeedCustomer() => await Execute("""
        DROP TABLE IF EXISTS [dbo].[CUSTOMER];
        CREATE TABLE [dbo].[CUSTOMER] (
            [CUSTOMER_NO] bigint PRIMARY KEY,
            [DISPLAY_NM] nvarchar(200) NOT NULL,
            [PROFILE_JSON] nvarchar(max) NOT NULL);
        INSERT INTO [dbo].[CUSTOMER] VALUES (7, N'Ada Lovelace', N'{"Language":"en"}');
        """);

    private Dictionary<string, string?> Settings(string source, StorageLifecycle lifecycle, DataSourceAccess access) =>
        new(fixture.SettingsForBoot(), StringComparer.Ordinal)
        {
            [$"Koan:Data:Sources:{source}:Adapter"] = "sqlserver",
            [$"Koan:Data:Sources:{source}:ConnectionString"] = fixture.ConnectionString,
            [$"Koan:Data:Sources:{source}:StorageLifecycle"] = lifecycle.ToString(),
            [$"Koan:Data:Sources:{source}:Access"] = access.ToString()
        };

    private async Task Execute(string sql)
    {
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<object?> Scalar(string sql)
    {
        await using var connection = new SqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    public sealed class LegacyCustomer : Entity<long>
    {
        public string DisplayName { get; set; } = "";
        public Profile Profile { get; set; } = new();
    }
    public sealed class Profile { public string Language { get; set; } = ""; }
    public sealed class PathCustomer : Entity<long>
    {
        public string Full { get; set; } = "";
        public string First { get; set; } = "";
    }
    public sealed class ReadOnlyCustomer : Entity<long> { public string DisplayName { get; set; } = ""; }
    public sealed class ExternalMissing : Entity<long> { public string Name { get; set; } = ""; }
}
