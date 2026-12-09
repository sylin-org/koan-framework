using Koan.Core;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.Sqlite.Tests.Specs;

public sealed class SqliteReplacementArchitectureSpec(SqliteFixture fixture) : IClassFixture<SqliteFixture>
{
    [Fact]
    public async Task Managed_and_explicit_maps_use_one_repository_execution_type()
    {
        var settings = new Dictionary<string, string?>(fixture.SettingsForBoot(), StringComparer.Ordinal)
        {
            ["Koan:Data:Sources:Mapped:Adapter"] = "sqlite",
            ["Koan:Data:Sources:Mapped:ConnectionString"] = fixture.ConnectionString
        };

        await using var host = await KoanIntegrationHost.Configure()
            .WithSettings(settings)
            .ConfigureServices(services => services.AddKoan(koan =>
                koan.Data.Source("Mapped").Map<MappedRecord>(map => map
                    .Container("MAPPED_REPLACEMENT_ARCHITECTURE")
                    .Key(item => item.Id).Name("ID")
                    .Property(item => item.Value).Name("VALUE"))))
            .Start(TestContext.Current.CancellationToken);

        var data = host.Services.GetRequiredService<Koan.Data.Core.IDataService>();
        var managed = data.GetScopeDiagnostics<ManagedRecord, string>().AdapterName;
        string mapped;
        using (Koan.Data.Core.EntityContext.Source("Mapped"))
            mapped = data.GetScopeDiagnostics<MappedRecord, string>().AdapterName;

        managed.Should().Be(mapped,
            "managed and mapped storage are physical shapes of one relational execution path");
    }

    public sealed class ManagedRecord : Entity
    {
        public string Value { get; set; } = "";
    }

    public sealed class MappedRecord : Entity
    {
        public string Value { get; set; } = "";
    }
}
