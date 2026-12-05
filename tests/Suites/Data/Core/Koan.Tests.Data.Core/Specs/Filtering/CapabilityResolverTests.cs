using AwesomeAssertions;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Stores;
using Xunit;

namespace Koan.Data.Filtering.Tests;

/// <summary>
/// Specs for interface-based capability binding (<see cref="DataCapabilities"/>):
/// a repository's capabilities are bound from the interfaces and traits it implements; an object without
/// data interfaces resolves to empty.
/// </summary>
public class CapabilityResolverTests
{
    private sealed class NativeRepo :
        IDataRepository<ProbeEntity, string>,
        IQueryRepository<ProbeEntity, string>,
        IBulkWrite<ProbeEntity, string>
    {
        public int? MaxItems => 50;
        public FilterSupport FilterSupport => FilterSupport.Full;
        public Task WriteMany(IReadOnlyList<(RecordKey<string> Key, StoredRecord<ProbeEntity> Record)> records, Koan.Data.Abstractions.Naming.ContainerName container, CancellationToken ct)
            => Task.CompletedTask;
        public Task<ProbeEntity?> Get(string id, CancellationToken ct = default) => Task.FromResult<ProbeEntity?>(null);
        public Task<IReadOnlyList<ProbeEntity?>> GetMany(IEnumerable<string> ids, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ProbeEntity?>>([]);
        public Task<ProbeEntity> Upsert(ProbeEntity model, CancellationToken ct = default) => Task.FromResult(model);
        public Task<bool> Delete(string id, CancellationToken ct = default) => Task.FromResult(false);
        public Task<int> UpsertMany(IEnumerable<ProbeEntity> models, CancellationToken ct = default) => Task.FromResult(0);
        public Task<int> DeleteMany(IEnumerable<string> ids, CancellationToken ct = default) => Task.FromResult(0);
        public Task<int> DeleteAll(CancellationToken ct = default) => Task.FromResult(0);
        public Task<long> RemoveAll(RemoveStrategy strategy, CancellationToken ct = default) => Task.FromResult(0L);
        public IBatchSet<ProbeEntity, string> CreateBatch() => throw new NotSupportedException();
        public Task<RepositoryQueryResult<ProbeEntity>> Query(QueryDefinition query, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CountResult> Count(QueryDefinition query, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class ProbeEntity : IEntity<string>
    {
        public string Id { get; set; } = string.Empty;
    }

    [Fact]
    public void DataCapabilities_For_reads_implemented_interfaces()
    {
        var caps = DataCapabilities.For(new NativeRepo(), "data.native");
        caps.Linq.Should().BeTrue();
        caps.BulkWrite.Should().BeTrue();
        caps.MaxWriteItems.Should().Be(50);
        caps.RawQuery.Should().BeFalse();
        caps.Owner.Should().Be("data.native");
    }

    [Fact]
    public void DataCapabilities_For_returns_empty_when_source_implements_no_data_contract()
    {
        var caps = DataCapabilities.For(new object(), "data.none");
        caps.AllCapabilityIds().Should().BeEmpty();
        caps.Owner.Should().Be("data.none");
    }
}
