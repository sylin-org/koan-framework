using System.Threading;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Core.Model;

namespace Koan.Tests.Canon.Unit.Specs.Runtime;

/// <summary>
/// Canon rules and observers belong to the host that composed them: what host A declares is not seen by host B and
/// does not run in host B's runtime, side by side in one process, even when B composes inside A's flow.
/// </summary>
public sealed class CanonHostIsolationSpec
{
    [Fact]
    public async Task Canon_rules_declared_in_one_host_are_not_seen_and_do_not_run_in_another()
    {
        var committedA = 0;
        var committedB = 0;

        await using var hostA = Compose(() => IsolatedCanon.Canon
            .OnIntake(c => c.Note = "intake-a")
            .OnRule(_ => "refused-in-a")
            .OnCommitted(_ => Interlocked.Increment(ref committedA)))
            .BuildServiceProvider();

        // Host B composes while host A is bound in this flow; its declarations still land in B alone.
        ServiceProvider hostB;
        using (AppHost.PushScope(hostA))
        {
            hostB = Compose(() => IsolatedCanon.Canon
                .OnCommitted(_ => Interlocked.Increment(ref committedB)))
                .BuildServiceProvider();
        }

        await using var _ = hostB;

        var catalogA = hostA.GetRequiredService<CanonGatewayCatalog>();
        var catalogB = hostB.GetRequiredService<CanonGatewayCatalog>();
        catalogA.Should().NotBeSameAs(catalogB);
        catalogA.Find<IsolatedCanon>()!.RuleSnapshot().Should().ContainSingle();
        catalogB.Find<IsolatedCanon>()!.RuleSnapshot().Should().BeEmpty("host A's rule never reaches host B");

        var inA = await RuntimeOf(hostA).Canonize(new IsolatedCanon { Code = "iso-a" });
        inA.Outcome.Should().Be(CanonizationOutcome.Parked, "host A's rule refuses the arrival");
        inA.Canonical.Note.Should().Be("intake-a");

        var inB = await RuntimeOf(hostB).Canonize(new IsolatedCanon { Code = "iso-b" });
        inB.Outcome.Should().Be(CanonizationOutcome.Canonized, "host A's rule does not run in host B");
        inB.Canonical.Note.Should().BeEmpty("host A's intake rule does not run in host B");

        Volatile.Read(ref committedB).Should().Be(1);
        Volatile.Read(ref committedA).Should().Be(0, "host A parked its arrival, and its observer never sees host B's");
    }

    /// <summary>
    /// A runtime over the host's declared canon catalog. (This suite holds deliberately malformed canon models, so the
    /// host's own discovered pipeline plan is not compiled here; the catalog is what the host composed.)
    /// </summary>
    private static CanonRuntime RuntimeOf(IServiceProvider host)
        => new CanonRuntimeBuilder()
            .UsePersistence(host.GetRequiredService<ICanonPersistence>())
            .UseGateways(host.GetRequiredService<CanonGatewayCatalog>())
            .ConfigurePipeline<IsolatedCanon>(_ => { })
            .Build();

    private static ServiceCollection Compose(Action declare)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ICanonPersistence>(new MemoryPersistence());
        services.AddKoan(declare);
        return services;
    }

    public sealed class IsolatedCanon : CanonEntity
    {
        [MatchKey]
        public string Code { get; set; } = "";

        public string Note { get; set; } = "";
    }

    private sealed class MemoryPersistence : ICanonPersistence
    {
        private readonly Dictionary<string, CanonIndex> _indexes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, object> _canonicals = new(StringComparer.OrdinalIgnoreCase);

        public Task<TModel?> GetCanonical<TModel>(string canonicalId, CancellationToken cancellationToken)
            where TModel : CanonEntity, new()
            => Task.FromResult(_canonicals.TryGetValue(canonicalId, out var entity) ? (TModel?)entity : null);

        public Task<TModel> PersistCanonical<TModel>(TModel entity, CancellationToken cancellationToken)
            where TModel : CanonEntity, new()
        {
            _canonicals[entity.Id] = entity;
            return Task.FromResult(entity);
        }

        public Task<CanonStage<TModel>> PersistStage<TModel>(CanonStage<TModel> stage, CancellationToken cancellationToken)
            where TModel : CanonEntity, new()
            => Task.FromResult(stage);

        public Task<CanonIndex?> GetIndex(string entityType, string key, CancellationToken cancellationToken)
            => Task.FromResult(_indexes.TryGetValue($"{entityType}::{key}", out var index) ? index : null);

        public Task UpsertIndex(CanonIndex index, CancellationToken cancellationToken)
        {
            _indexes[$"{index.EntityType}::{index.Key}"] = index;
            return Task.CompletedTask;
        }
    }
}
