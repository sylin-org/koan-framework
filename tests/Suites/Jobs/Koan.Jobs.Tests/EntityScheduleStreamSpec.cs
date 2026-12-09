#nullable enable
using Koan.Core.Diagnostics;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Core.Filtering;
using Koan.Data.Core.Infrastructure;
using Koan.Data.Core.Model;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Sorting;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Jobs.Tests;

/// <summary>
/// An entity schedule reads its set through the Entity stream. A store that streams honestly runs the schedule in
/// batches; a store that breaks the stream's contract is a fault, and the fault reaches the schedule's failure path
/// instead of being hidden behind a materialised read that leaves a Rejected stream fact while the work succeeds.
/// </summary>
public sealed class EntityScheduleStreamSpec
{
    [Fact]
    public async Task A_schedule_runs_in_batches_over_a_store_that_streams()
    {
        var rows = new ScheduleStreamRows();
        await using var host = await StartOver(rows);
        rows.Items.AddRange(Rows(5));

        await host.TriggerDue();

        rows.Visited.Should().Equal("0001", "0002", "0003", "0004", "0005");
        rows.QueryCalls.Should().BeGreaterThan(1, "a batch of two over five rows takes more than one read");
        var fact = StreamFact(host);
        fact.State.Should().Be(KoanFactState.Selected);
        fact.ReasonCode.Should().Be(Constants.Diagnostics.Reasons.StoreJudgedRead);
    }

    [Fact]
    public async Task A_store_that_breaks_the_stream_fails_the_schedule_instead_of_being_read_whole()
    {
        var rows = new ScheduleStreamRows { ReturnOneExtraRow = true };
        await using var host = await StartOver(rows);
        rows.Items.AddRange(Rows(5));

        var run = () => host.TriggerDue();

        var refusal = (await run.Should().ThrowAsync<QueryStreamRejectedException>()).Which;
        refusal.ReasonCode.Should().Be(Constants.Diagnostics.Reasons.StreamPageLimitExceeded);
        rows.Visited.Should().BeEmpty("no row is handled from a read the store did not bound");
        rows.QueryCalls.Should().Be(1, "the refused read is not followed by a whole read");
        StreamFact(host).State.Should().Be(KoanFactState.Rejected);
    }

    private static Task<JobsHarness> StartOver(ScheduleStreamRows rows)
        => JobsHarness.StartWithSettings(
            // The ledger stays on the in-memory store; only the scheduled Entity lives on the spec's store.
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Environment"] = "Test",
                ["Koan:Data:Sources:Default:Adapter"] = "inmemory",
            },
            configureServices: services => services.AddSingleton<IDataStoreFactory>(new ScheduleStreamStoreFactory(rows)),
            declare: () => StreamedItem.Schedule.Every(
                TimeSpan.FromMinutes(5),
                where: item => item.Active,
                action: (item, _) =>
                {
                    rows.Visited.Add(item.Id);
                    return Task.CompletedTask;
                },
                batchSize: 2));

    private static IEnumerable<StreamedItem> Rows(int count)
        => Enumerable.Range(1, count).Select(index => new StreamedItem { Id = index.ToString("D4"), Active = true });

    /// <summary>The read plan's one fact for the schedule's identity-ordered stream (card RW4).</summary>
    private static KoanFact StreamFact(JobsHarness host)
        => host.Services.GetRequiredService<IKoanRuntimeFacts>().Current.Facts.Single(fact =>
            fact.Code == Constants.Diagnostics.Codes.ReadPlan
            && fact.Subject.EndsWith($"{nameof(StreamedItem)}:stream:+Id", StringComparison.Ordinal));

    [DataAdapter(ScheduleStreamStoreFactory.ProviderId)]
    internal sealed class StreamedItem : Entity
    {
        public bool Active { get; set; }
    }

    /// <summary>The rows of one store, and whether it lies about the page it took by returning one row more.</summary>
    private sealed class ScheduleStreamRows
    {
        public List<StreamedItem> Items { get; } = [];
        public List<string> Visited { get; } = [];
        public bool ReturnOneExtraRow { get; init; }
        public int QueryCalls { get; set; }
    }

    private sealed class ScheduleStreamStoreFactory(ScheduleStreamRows rows) : IDataStoreFactory
    {
        public const string ProviderId = "schedule-stream-spec";

        public string Provider => ProviderId;

        public StoreProfile Profile { get; } = new(memoryResident: true);

        public IDataStore<TEntity, TKey> Create<TEntity, TKey>(IServiceProvider services, IDataStoreBinding binding)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
            => typeof(TEntity) == typeof(StreamedItem) && typeof(TKey) == typeof(string)
                ? (IDataStore<TEntity, TKey>)(object)new ScheduleStreamStore(rows)
                : throw new InvalidOperationException($"The schedule stream store cannot hold {typeof(TEntity).Name}.");

        public StorageNamingCapability GetNamingCapability(IServiceProvider services)
            => new()
            {
                Style = StorageNamingStyle.EntityType,
                PartitionSeparator = '#',
                Partition = PartitionTokenPolicy.Default
            };
    }

    /// <summary>A store that filters, orders and pages every query, and declares that it bounds its pages.</summary>
    private sealed class ScheduleStreamStore(ScheduleStreamRows rows)
        : IDataStore<StreamedItem, string>, IStoreQuery<StreamedItem, string>
    {
        public FilterSupport FilterSupport => FilterSupport.Full;
        public FilterExecutionProfile FilterExecution { get; } = new(FilterExecutionKind.Native, SupportsBoundedCandidates: true);
        public Koan.Data.Abstractions.Sorting.WindowSupport Window { get; } = new(static _ => true, Koan.Data.Abstractions.Sorting.NullPlacement.Low);

        public Task<RepositoryQueryResult<StreamedItem>> Query(QueryDefinition query, ContainerName container, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            rows.QueryCalls++;
            IEnumerable<StreamedItem> selected = rows.Items.ToList();
            if (StoreWindow.FilterWithSeek(query) is { } filter)
                selected = selected.Where(InMemoryFilterEvaluator.Compile<StreamedItem>(filter));
            var ordered = InMemorySorter.Apply(selected.ToList(), query.Sort);
            IReadOnlyList<StreamedItem> page = query.HasPagination
                ? ordered.Skip(query.EffectiveOffset()).Take(query.EffectivePageSize() + (rows.ReturnOneExtraRow ? 1 : 0)).ToList()
                : ordered;
            return Task.FromResult(new RepositoryQueryResult<StreamedItem>
            {
                Items = page,
                FilterHandled = query.Filter is not null,
                CountExecution = CountExecutionKind.None,
                WindowApplied = query.HasWindow
            });
        }

        public Task<CountResult> Count(QueryDefinition query, ContainerName container, CancellationToken ct = default)
            => Task.FromResult(CountResult.Exact(rows.Items.Count));

        public Task<StoredRecord<StreamedItem>?> Read(RecordKey<string> key, ContainerName container, CancellationToken ct)
            => Task.FromResult(rows.Items.FirstOrDefault(item => item.Id == key.Identity) is { } found
                ? new StoredRecord<StreamedItem>(found)
                : null);

        public Task Write(RecordKey<string> key, StoredRecord<StreamedItem> record, ContainerName container, CancellationToken ct)
        {
            rows.Items.RemoveAll(item => item.Id == key.Identity);
            rows.Items.Add(record.Entity);
            return Task.CompletedTask;
        }

        public Task<bool> Remove(RecordKey<string> key, ContainerName container, CancellationToken ct)
            => Task.FromResult(rows.Items.RemoveAll(item => item.Id == key.Identity) > 0);

        public async IAsyncEnumerable<StoredRecord<StreamedItem>> Scan(
            ScanRequest request,
            ContainerName container,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            foreach (var item in rows.Items.ToList())
            {
                ct.ThrowIfCancellationRequested();
                yield return new StoredRecord<StreamedItem>(item);
            }
        }

        public Task<long?> Clear(ContainerName container, CancellationToken ct)
        {
            var removed = rows.Items.Count;
            rows.Items.Clear();
            return Task.FromResult<long?>(removed);
        }
    }
}
