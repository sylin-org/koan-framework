using System.Collections.Generic;
using System.Linq;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Core;
using Koan.Core.Observability.Health;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.SqlServer.Tests.Specs.Health;

public sealed class SqlServerCapabilitiesAndHealthTests(SqlServerFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<SqlServerFixture>(fixture, output)
{
    [Fact]
    public async Task Capabilities_and_health_are_reported()
    {
        RequireBackingStore();
        await using var host = await Boot();

        var contributors = host.Services.GetRequiredService<IEnumerable<IHealthContributor>>();
        var sql = contributors.First(c => c.Name == "data:sqlserver");
        var report = await sql.Check(default);
        report.State.Should().Be(HealthState.Healthy);

        var data = host.Services.GetRequiredService<IDataService>();
        var repo = data.GetRepository<TestEntity, string>();

        // D6: negotiate via DataCapabilities.For(...).
        var caps = DataCapabilities.For(repo, repo.GetType().Name);
        caps.RawQuery.Should().BeTrue();
        caps.Linq.Should().BeTrue();
        caps.AtomicBatch.Should().BeTrue();
        caps.BulkRemove.Should().BeTrue();
        caps.BulkWrite.Should().BeTrue();
    }

    public sealed record TestEntity(string Id) : IEntity<string>
    {
        public string? Name { get; init; }
        public int Age { get; init; }
    }
}
