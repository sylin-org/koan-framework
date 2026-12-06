using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core.Model;
using Koan.Tests.Data.Core.Support;

namespace Koan.Tests.Data.Core.Specs;

public sealed class PrimitivePathUpsertOutcomeAndCapabilitiesSpec
{
    private sealed class PlainRecord : Entity<string>
    {
        [Identifier] public override string Id { get; set; } = default!;
        public string Label { get; set; } = "";
    }

    private sealed class VersionedRecord : Entity<string>
    {
        [Identifier] public override string Id { get; set; } = default!;
        public string Label { get; set; } = "";
        [Version] public long Version { get; set; }
    }

    private sealed class SampleGuidEntity : Entity<Guid>
    {
        public string Name { get; set; } = "";
    }

    private sealed class RawGuidRepository :
        IDataRepository<SampleGuidEntity, Guid>,
        IQueryRepository<SampleGuidEntity, Guid>,
        IInsertOnlyRepository<SampleGuidEntity, Guid>,
        IConditionalWriteRepository<SampleGuidEntity, Guid>,
        IMutationOutcomeRepository<SampleGuidEntity, Guid>,
        IBulkRemove<Guid>,
        IInstructionExecutor<SampleGuidEntity>
    {
        public FilterSupport FilterSupport => FilterSupport.Full;
        public bool SupportsFastCount => true;
        public int? MaxItems => 25;
        public bool ReportsItemOutcomes => true;
        public Task<SampleGuidEntity?> Get(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SampleGuidEntity?>> GetMany(IEnumerable<Guid> ids, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<SampleGuidEntity> Upsert(SampleGuidEntity model, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> Delete(Guid id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> UpsertMany(IEnumerable<SampleGuidEntity> models, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> DeleteMany(IEnumerable<Guid> ids, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> DeleteAll(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<long> RemoveAll(RemoveStrategy strategy, CancellationToken ct = default) => throw new NotSupportedException();
        public IBatchSet<SampleGuidEntity, Guid> CreateBatch() => throw new NotSupportedException();
        public Task<RepositoryQueryResult<SampleGuidEntity>> Query(QueryDefinition query, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CountResult> Count(QueryDefinition query, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MutationResult<SampleGuidEntity, Guid>> Insert(SampleGuidEntity model, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> ConditionalReplace(SampleGuidEntity model, Filter guard, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<MutationResult<SampleGuidEntity, Guid>> UpsertWithOutcome(SampleGuidEntity model, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> RemoveMany(IReadOnlyList<RecordKey<Guid>> keys, ContainerName container, CancellationToken ct) => throw new NotSupportedException();
        public Task<TResult> Execute<TResult>(Instruction instruction, CancellationToken ct = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task InMemory_SaveWithOutcome_and_UpsertWithOutcome_classify_insert_and_update()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create(
            extraSettings: new Dictionary<string, string?> { ["Koan:Data:Sources:Default:Adapter"] = "inmemory" });
        using var scope = EntityContext.With(adapter: "inmemory", partition: $"outcome-{Guid.CreateVersion7():n}");
        var ct = TestContext.Current.CancellationToken;
        Data<PlainRecord, string>.Capabilities.MutationOutcomes.Should().BeTrue();
        var plain = new PlainRecord { Id = "p-1", Label = "v1" };
        var created = await plain.SaveWithOutcome(ct);
        created.Outcome.Should().Be(MutationOutcome.Inserted);
        created.Key.Should().Be("p-1");
        created.CommitOutcome.Should().Be(DataCommitOutcome.Committed);
        plain.Label = "v2";
        var updated = await Data<PlainRecord, string>.UpsertWithOutcome(plain, ct);
        updated.Outcome.Should().Be(MutationOutcome.Updated);
        updated.Key.Should().Be("p-1");
        (await PlainRecord.Get("p-1", ct))!.Label.Should().Be("v2");
        var versioned = new VersionedRecord { Id = "v-1", Label = "first" };
        (await versioned.SaveWithOutcome(ct)).Outcome.Should().Be(MutationOutcome.Inserted);
        versioned.Label = "second";
        (await versioned.SaveWithOutcome(ct)).Outcome.Should().Be(MutationOutcome.Updated);
        (await VersionedRecord.Get("v-1", ct))!.Label.Should().Be("second");
    }

    [Fact]
    public void DataCapabilities_For_resolves_value_keyed_repository_without_IHasDataCapabilities()
    {
        var caps = DataCapabilities.For(new RawGuidRepository(), "raw-guid");

        caps.Owner.Should().Be("raw-guid");
        caps.Query.Should().BeTrue();
        caps.Linq.Should().BeTrue();
        caps.FastCount.Should().BeTrue();
        caps.FilterSupport.Should().Be(FilterSupport.Full);
        caps.InsertOnly.Should().BeTrue();
        caps.ConditionalReplace.Should().BeTrue();
        caps.MutationOutcomes.Should().BeTrue();
        caps.RowScoped.Should().BeTrue();
        caps.BulkRemove.Should().BeTrue();
        caps.MaxRemoveItems.Should().Be(25);
        caps.ReportsRemoveOutcomes.Should().BeTrue();
        caps.Instructions.Should().BeTrue();
    }
}
