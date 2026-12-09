using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Routing;
using Koan.Data.Core.Scope;
using Koan.Data.Core.Stores;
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
            .Start(TestContext.Current.CancellationToken);
        using var scope = host.Enter();
        var ct = TestContext.Current.CancellationToken;
        var now = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        var binding = host.Services.GetRequiredService<SourceBindings>().For(typeof(ExpiringReference));
        var operation = DataOperationContext.Capture(DataScopeBinding.Empty, "seed read-only TTL fixture", binding.Variants, null, ct);
        var raw = binding.Path<ExpiringReference, string>();
        var expired = new ExpiringReference { Code = "expired", ExpiresAt = now.AddDays(-1) };
        await raw.Upsert(operation, StoreCall.None, expired, ct);

        var pipeline = (ITtlPurgeableRepository)host.Services.GetRequiredService<IDataService>()
            .GetRepository<ExpiringReference, string>();
        var purged = await pipeline.PurgeExpired(now, BatchSize, ct);

        purged.Should().Be(0);
        (await raw.Get(operation, expired.Id, ct)).Should().NotBeNull("a read-only Entity's expired rows remain");

        // The control: the same row of a writable Entity is purged, so the refusal above is the policy's.
        await Data<ExpiringNote, string>.Upsert(new ExpiringNote { Code = "expired", ExpiresAt = now.AddDays(-1) }, ct);
        var writable = (ITtlPurgeableRepository)host.Services.GetRequiredService<IDataService>()
            .GetRepository<ExpiringNote, string>();
        (await writable.PurgeExpired(now, BatchSize, ct)).Should().Be(1);
    }

    [Fact]
    public async Task The_purge_reads_the_rows_the_not_expired_scope_hides_across_batches_and_keeps_the_rest()
    {
        await using var host = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "inmemory")
            .ConfigureServices(services => services.AddKoan())
            .Start(TestContext.Current.CancellationToken);
        using var scope = host.Enter();
        var ct = TestContext.Current.CancellationToken;
        var now = new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        var binding = host.Services.GetRequiredService<SourceBindings>().For(typeof(ExpiringNote));
        var operation = DataOperationContext.Capture(DataScopeBinding.Empty, "seed TTL purge fixture", binding.Variants, null, ct);
        var raw = binding.Path<ExpiringNote, string>();
        var expired = Enumerable.Range(1, 5)
            .Select(index => new ExpiringNote { Code = $"expired-{index}", ExpiresAt = now.AddDays(-index) }).ToArray();
        var kept = new ExpiringNote { Code = "kept", ExpiresAt = null };
        foreach (var note in expired) await raw.Upsert(operation, StoreCall.None, note, ct);
        await raw.Upsert(operation, StoreCall.None, kept, ct);

        var pipeline = (ITtlPurgeableRepository)host.Services.GetRequiredService<IDataService>()
            .GetRepository<ExpiringNote, string>();
        // A batch of two over five lapsed rows: the feed continues by seek past every batch it deleted.
        var purged = await pipeline.PurgeExpired(now, 2, ct);

        purged.Should().Be(5);
        foreach (var note in expired)
            (await raw.Get(operation, note.Id, ct)).Should().BeNull("a lapsed row is purged though the scope hides it from reads");
        (await raw.Get(operation, kept.Id, ct)).Should().NotBeNull("a row with no expiry is not lapsed");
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
