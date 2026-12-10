using AwesomeAssertions;
using Koan.Core.Scope;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Tests.Data.Core.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Tests.Data.Core.Specs.Pipeline;

public sealed class TtlPurgeScopesSpec
{
    [DataAdapter("inmemory")]
    public sealed class ScopedSession : Entity
    {
        [Ttl]
        [ExpiresAfter("30m")]
        public DateTimeOffset ExpiresAt { get; set; }
    }

    private sealed class MutableTimeProvider(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

    private sealed class PartitionScopes(params string[] partitions) : IMaintenanceScopes
    {
        public async Task ForEach(Func<CancellationToken, Task> work, CancellationToken ct = default)
        {
            foreach (var partition in partitions)
                using (EntityContext.Partition(partition))
                    await work(ct);
        }
    }

    private sealed class CapturingLogger : ILogger<TtlPurgeService>
    {
        public List<LogLevel> Levels { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Levels.Add(logLevel);
    }

    [Fact]
    public async Task Purge_runs_once_inside_each_maintenance_scope_so_scoped_rows_are_purged()
    {
        var start = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        var clock = new MutableTimeProvider(start);
        var partitionA = $"a-{Guid.CreateVersion7():n}";
        var partitionB = $"b-{Guid.CreateVersion7():n}";

        await using var runtime = await DataCoreRuntimeFixture.Create(
            configureServices: services =>
            {
                services.AddSingleton<TimeProvider>(clock);
                services.AddSingleton<IMaintenanceScopes>(new PartitionScopes(partitionA, partitionB));
            });

        using (EntityContext.Partition(partitionA)) await new ScopedSession().Save(TestContext.Current.CancellationToken);
        using (EntityContext.Partition(partitionB)) await new ScopedSession().Save(TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromMinutes(31));

        var purged = await runtime.Services.GetRequiredService<TtlPurgeService>().PurgeOnce(TestContext.Current.CancellationToken);

        purged.Should().BeGreaterThanOrEqualTo(2, "each scope the maintenance walk yields has its expired rows purged");
    }

    [Fact]
    public async Task A_type_whose_required_scope_is_missing_is_warned_once_and_not_counted_silently()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create();
        var logger = new CapturingLogger();
        var service = new TtlPurgeService(runtime.Services, Options.Create(new TtlPurgeOptions()), logger);
        Func<CancellationToken, Task<long>> needsScope = _ =>
            throw new ScopeRequiredException("tenant", "entity ttl purge", "Run inside a tenant.");

        (await service.PurgeEntity(typeof(ScopedSession), needsScope, TestContext.Current.CancellationToken)).Should().Be(0);
        (await service.PurgeEntity(typeof(ScopedSession), needsScope, TestContext.Current.CancellationToken)).Should().Be(0);

        logger.Levels.Should().ContainSingle().Which.Should().Be(LogLevel.Warning);
    }
}
