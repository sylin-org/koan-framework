using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.StorageOverlays;

/// <summary>
/// DATA-0183 rule 3 (trap 3): TTL expiry is a delete, so a read-only Entity is never purged, exactly as a read-only
/// source ceiling is not.
/// </summary>
public sealed class ReadOnlyTtlPurgeSpec
{
    private const int BatchSize = 100;

    [Fact]
    public async Task Expired_rows_of_a_read_only_entity_are_not_purged()
    {
        await using var host = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "inmemory")
            .ConfigureServices(services => services.AddKoan())
            .StartAsync(TestContext.Current.CancellationToken);
        using var scope = host.Enter();
        var ct = TestContext.Current.CancellationToken;
        var now = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        var raw = host.Services.GetServices<IDataAdapterFactory>()
            .Single(factory => string.Equals(factory.Provider, "inmemory", StringComparison.OrdinalIgnoreCase))
            .Create<ExpiringReference, string>(host.Services, DataSourcePlan.Default.Source);
        var expired = new ExpiringReference { Code = "expired", ExpiresAt = now.AddDays(-1) };
        await raw.Upsert(expired, ct);

        var pipeline = (ITtlPurgeableRepository)host.Services.GetRequiredService<IDataService>()
            .GetRepository<ExpiringReference, string>();
        var purged = await pipeline.PurgeExpiredAsync(now, BatchSize, ct);

        purged.Should().Be(0);
        (await raw.Get(expired.Id, ct)).Should().NotBeNull("a read-only Entity's expired rows remain");

        // The control: the same row of a writable Entity is purged, so the refusal above is the policy's.
        await Data<ExpiringNote, string>.Upsert(new ExpiringNote { Code = "expired", ExpiresAt = now.AddDays(-1) }, ct);
        var writable = (ITtlPurgeableRepository)host.Services.GetRequiredService<IDataService>()
            .GetRepository<ExpiringNote, string>();
        (await writable.PurgeExpiredAsync(now, BatchSize, ct)).Should().Be(1);
    }

    private sealed class ExpiringNote : Entity
    {
        public string Code { get; set; } = "";

        [Ttl]
        public DateTimeOffset? ExpiresAt { get; set; }
    }

    [Storage(ReadOnly = true)]
    private sealed class ExpiringReference : Entity
    {
        public string Code { get; set; } = "";

        [Ttl]
        public DateTimeOffset? ExpiresAt { get; set; }
    }
}
