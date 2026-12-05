using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Naming;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Serialization;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.InMemory;
using Koan.Data.Core;
using Koan.Data.Core.Filtering;
using Koan.Data.Core.Model;
using Koan.Data.Core.Naming;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Routing;
using Koan.Data.Core.Scope;
using Koan.Data.Core.Stores;
using Koan.Testing.Integration;
using Koan.Tests.Data.Core.Specs.Entities;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Tools;

public sealed class DataToolsSpec
{
    public enum ToolTier { Free, Pro, Enterprise }

    public sealed class ToolItem : IEntity<string>
    {
        public string Id { get; set; } = "";
        public string Category { get; set; } = "";
        public string? NullableTag { get; set; }
        public int Score { get; set; }
        public ToolTier Tier { get; set; }
        public List<string> Tags { get; set; } = [];
    }

    [Index(Fields = [nameof(VeryLongCompositeColumnAlpha), nameof(VeryLongCompositeColumnBeta)])]
    public sealed class IndexedToolEntity : IEntity<string>
    {
        public string Id { get; set; } = "";
        [Index(Unique = true)]
        public string Email { get; set; } = "";
        public string VeryLongCompositeColumnAlpha { get; set; } = "";
        public string VeryLongCompositeColumnBeta { get; set; } = "";
        [Ttl]
        public DateTimeOffset? ExpiresAt { get; set; }
        [Searchable(Weight = 2.5)]
        public string Title { get; set; } = "";
    }

    [Fact]
    public void FilterWalker_with_equality_only_spelling_hands_others_to_residual_and_matches_reference_evaluator()
    {
        var corpus = new[]
        {
            new ToolItem { Id = "1", Category = "alpha", NullableTag = "hot", Score = 10, Tier = ToolTier.Free, Tags = ["x", "y"] },
            new ToolItem { Id = "2", Category = "alpha", NullableTag = null, Score = 25, Tier = ToolTier.Pro, Tags = ["y"] },
            new ToolItem { Id = "3", Category = "beta", NullableTag = "cold", Score = 50, Tier = ToolTier.Pro, Tags = ["z"] },
            new ToolItem { Id = "4", Category = "gamma", NullableTag = null, Score = 75, Tier = ToolTier.Enterprise, Tags = [] }
        };

        var eqSpelling = new EqualityOnlySpelling();

        // Scalar Eq receives typed CLR value even when built from string enum name.
        Filter[] filters =
        [
            Filter.Eq(nameof(ToolItem.Category), "alpha"),
            Filter.On(FieldPath.Of(nameof(ToolItem.Tier)), FilterOperator.Eq, FilterValue.Of("Pro")),
            Filter.All(
                Filter.Eq(nameof(ToolItem.Category), "alpha"),
                Filter.On(FieldPath.Of(nameof(ToolItem.Score)), FilterOperator.Gt, FilterValue.Of(15))),
            Filter.Any(
                Filter.Eq(nameof(ToolItem.Category), "alpha"),
                Filter.On(FieldPath.Of(nameof(ToolItem.Score)), FilterOperator.Gte, FilterValue.Of(50))),
            Filter.On(FieldPath.Of(nameof(ToolItem.Tags)), FilterOperator.Has, FilterValue.Of("y")),
            Filter.On(FieldPath.Of(nameof(ToolItem.NullableTag)), FilterOperator.In, FilterValue.Many(["hot", null])),
            Filter.Negate(Filter.Eq(nameof(ToolItem.Category), "beta")),
            new AllOf([]),
            new AnyOf([])
        ];

        foreach (var filter in filters)
        {
            var walked = FilterWalker.Walk(filter, eqSpelling, typeof(ToolItem));
            var expectedIds = corpus.Where(InMemoryFilterEvaluator.Compile<ToolItem>(filter)).Select(static x => x.Id).ToArray();

            var actualIds = walked.MatchesNone
                ? []
                : corpus
                    .Where(walked.Node ?? (static _ => true))
                    .Where(walked.Residual is null ? (static _ => true) : InMemoryFilterEvaluator.Compile<ToolItem>(walked.Residual))
                    .Select(static x => x.Id)
                    .ToArray();

            actualIds.Should().Equal(expectedIds, $"walked result must match reference evaluator for {filter}");
        }

        // Verify typed value handoff on Eq(Tier = "Pro") -> arrived as ToolTier.Pro (not string).
        eqSpelling.CapturedValues.Should().Contain(v => v != null && v.GetType() == typeof(ToolTier) && (ToolTier)v == ToolTier.Pro);

        // Verify null-splitting on a spelling declaring Eq, Ne, In, Nin with zero residual.
        var setSpelling = new SetAndNullSpelling();
        var inWithNull = Filter.On(FieldPath.Of(nameof(ToolItem.NullableTag)), FilterOperator.In, FilterValue.Many(["hot", null]));
        var inWalked = FilterWalker.Walk(inWithNull, setSpelling, typeof(ToolItem));
        inWalked.Residual.Should().BeNull();
        corpus.Where(inWalked.Node!).Select(static x => x.Id).Should().Equal(
            corpus.Where(InMemoryFilterEvaluator.Compile<ToolItem>(inWithNull)).Select(static x => x.Id));

        var ninWithNull = Filter.On(FieldPath.Of(nameof(ToolItem.NullableTag)), FilterOperator.Nin, FilterValue.Many(["cold", null]));
        var ninWalked = FilterWalker.Walk(ninWithNull, setSpelling, typeof(ToolItem));
        ninWalked.Residual.Should().BeNull();
        corpus.Where(ninWalked.Node!).Select(static x => x.Id).Should().Equal(
            corpus.Where(InMemoryFilterEvaluator.Compile<ToolItem>(ninWithNull)).Select(static x => x.Id));

        var onlyNull = Filter.On(FieldPath.Of(nameof(ToolItem.NullableTag)), FilterOperator.In, FilterValue.Many([null]));
        FilterWalker.Walk(onlyNull, eqSpelling, typeof(ToolItem)).Residual.Should().NotBeNull("In is undeclared on EqualityOnlySpelling so FilterSplitter routes it to residual");

        var onlyNullWalked = FilterWalker.Walk(onlyNull, setSpelling, typeof(ToolItem));
        onlyNullWalked.Residual.Should().BeNull();
        corpus.Where(onlyNullWalked.Node!).Select(static x => x.Id).Should().Equal("2", "4");

        var emptyIn = Filter.On(FieldPath.Of(nameof(ToolItem.Category)), FilterOperator.In, FilterValue.Many([]));
        FilterWalker.Walk(emptyIn, setSpelling, typeof(ToolItem)).MatchesNone.Should().BeTrue();

        // Not(In) lowers as Nin and Not(Nin) lowers as In when the spelling supports the complement operator (DATA-0162, Rel RL2).
        var notInWalked = FilterWalker.Walk(new Not(Filter.In(nameof(ToolItem.NullableTag), ["hot"])), setSpelling, typeof(ToolItem));
        notInWalked.Residual.Should().BeNull();
        corpus.Where(notInWalked.Node!).Select(static x => x.Id).Should().Equal(
            corpus.Where(InMemoryFilterEvaluator.Compile<ToolItem>(Filter.On(FieldPath.Of(nameof(ToolItem.NullableTag)), FilterOperator.Nin, FilterValue.Many(["hot"])))).Select(static x => x.Id));

        var notNinWalked = FilterWalker.Walk(new Not(Filter.On(FieldPath.Of(nameof(ToolItem.NullableTag)), FilterOperator.Nin, FilterValue.Many(["cold", null]))), setSpelling, typeof(ToolItem));
        notNinWalked.Residual.Should().BeNull();
        corpus.Where(notNinWalked.Node!).Select(static x => x.Id).Should().Equal(
            corpus.Where(InMemoryFilterEvaluator.Compile<ToolItem>(Filter.In(nameof(ToolItem.NullableTag), ["cold", null]))).Select(static x => x.Id));

        // IssueFieldName refuses control characters (DATA-0187).
        var badField = () => StorageNameGenerator.IssueFieldName("Meta.bad\0key");
        badField.Should().Throw<NotSupportedException>().WithMessage("*control character*");
    }

    [Fact]
    public void StoredDocumentWriter_preserves_polymorphism_and_managed_scope_fields()
    {
        var record = new StoredRecord<GeneratedFamilyMedia>(
            new GeneratedFamilyAnime { Id = "d-1", Kind = "collie", Episodes = 12 },
            new Dictionary<string, object?> { ["__tenant"] = "acme" });
        var scopeFields = new[] { new DataScopeField("tenant", "__tenant", typeof(string)) };

        var json = StoredDocumentWriter.WriteJson(record);
        var fromJson = StoredDocumentWriter.Read<GeneratedFamilyMedia>(json, scopeFields);
        fromJson.Entity.Should().BeOfType<GeneratedFamilyAnime>().Which.Episodes.Should().Be(12);
        fromJson.Managed.Should().ContainKey("__tenant").WhoseValue.Should().Be("acme");

        var utf8 = StoredDocumentWriter.WriteUtf8(record);
        var fromUtf8 = StoredDocumentWriter.Read<GeneratedFamilyMedia>(utf8, scopeFields);
        fromUtf8.Entity.Should().BeOfType<GeneratedFamilyAnime>().Which.Id.Should().Be("d-1");
        fromUtf8.Managed!["__tenant"].Should().Be("acme");

        FluentActions.Invoking(() => StoredDocumentWriter.Read<ToolItem>("{invalid"))
            .Should().Throw<InvalidDataException>();
    }

    [Fact]
    public async Task StorageVariant_caches_deterministic_IndexPlan_with_grammar_clamping_and_ordered_scope_contributors()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await KoanIntegrationHost.Configure()
            .ConfigureServices(services =>
            {
                services.AddKoan();
                services.AddSingleton<IIndexScopeContributor>(new StubIndexScopeContributor("b-second", 20, ["scope_b"]));
                services.AddSingleton<IIndexScopeContributor>(new StubIndexScopeContributor("a-first", 10, ["scope_a"]));
            })
            .Start(ct);

        var grammar = new NameGrammar { MaxBytes = 32, Casing = NameCasing.Snake };
        var container = StorageNameGenerator.Compose(typeof(IndexedToolEntity), partition: null, new StorageNamingCapability(), grammar, services: host.Services);
        var variant = new StorageVariant(null, "", container);
        var descriptor = EntityDescriptor.For<IndexedToolEntity>();

        var plan1 = variant.GetIndexPlan(descriptor, grammar, host.Services);
        var plan2 = variant.GetIndexPlan(descriptor, grammar, host.Services);
        plan2.Should().BeSameAs(plan1);

        plan1.Indexes.Should().NotBeEmpty();
        plan1.Indexes.Should().OnlyContain(idx => Encoding.UTF8.GetByteCount(idx.Name.Value) <= 32);

        var uniqueEmail = plan1.Indexes.Single(static idx => idx.Unique && !idx.IsPrimaryKey);
        uniqueEmail.Members.Select(static m => m.Value).Should().Equal(nameof(IndexedToolEntity.Email));
        uniqueEmail.ScopeLeadingMembers.Select(static m => m.Value).Should().Equal("scope_a", "scope_b");

        var ttlIndex = plan1.Indexes.Single(static idx => idx.Ttl);
        ttlIndex.Members.Select(static m => m.Value).Should().Equal(nameof(IndexedToolEntity.ExpiresAt));

        plan1.TextFields.Should().ContainSingle(f => f.Member.Value == nameof(IndexedToolEntity.Title) && f.Weight == 2.5);
    }

    [Fact]
    public async Task DataBatching_chunks_slices_and_fans_out_with_bounded_concurrency_and_ordered_results()
    {
        var chunks = DataBatching.Chunk([1, 2, 3, 4, 5], maxItems: 2).ToArray();
        chunks.Should().HaveCount(3);
        chunks[0].Should().Equal(1, 2);
        chunks[1].Should().Equal(3, 4);
        chunks[2].Should().Equal(5);

        var slices = DataBatching.SliceIdentitySet(["k1", "k2", "k3", "k4", "k5"], maxMembers: 2);
        slices.Should().HaveCount(3);
        slices[1].Should().Equal("k3", "k4");
        DataBatching.SliceIdentitySet(["k1", "k2"], maxMembers: null).Should().ContainSingle().Which.Should().Equal("k1", "k2");

        var inFlight = 0;
        var peakConcurrency = 0;
        var inputs = Enumerable.Range(0, 8).ToArray();

        var results = await DataBatching.FanOut(
            inputs,
            maxConcurrency: 2,
            async (value, ct) =>
            {
                var active = Interlocked.Increment(ref inFlight);
                UpdatePeak(ref peakConcurrency, active);
                try
                {
                    // Reverse delay so later indices finish faster than earlier indices.
                    await Task.Delay(TimeSpan.FromMilliseconds((8 - value) * 5), ct);
                    return value * 10;
                }
                finally
                {
                    Interlocked.Decrement(ref inFlight);
                }
            },
            TestContext.Current.CancellationToken);

        peakConcurrency.Should().BeLessThanOrEqualTo(2);
        results.Should().Equal(0, 10, 20, 30, 40, 50, 60, 70);
    }

    [Fact]
    public async Task RevisionRetry_resolves_concurrent_conditional_writes_and_retries_non_conflicting_updates()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await KoanIntegrationHost.Configure()
            .ConfigureServices(services => services.AddKoan())
            .Start(ct);

        var binding = host.Services.GetRequiredService<SourceBindings>().For(typeof(ToolItem));
        var store = new RevisionedMemoryStore(new InMemoryAdapterFactory().Create<ToolItem, string>(host.Services, binding));
        var container = new ContainerName("ToolItem");
        var key = new RecordKey<string>("doc-1", "doc-1");

        await store.Write(key, new StoredRecord<ToolItem>(new ToolItem { Id = "doc-1", Category = "pending", Score = 10 }), container, ct);

        // Race 1: both readers observe rev=1 before either commits; winner changes Category="won", loser guard (Category=="pending") returns false.
        var writerARead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writerBRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWrites = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readCount = 0;
        store.OnRead = async () =>
        {
            var seq = Interlocked.Increment(ref readCount);
            if (seq == 1) writerARead.TrySetResult();
            else if (seq == 2) writerBRead.TrySetResult();
            if (seq <= 2) await releaseWrites.Task;
        };

        var winnerTask = RevisionRetry.ReplaceConditional(
            store, key,
            new StoredRecord<ToolItem>(new ToolItem { Id = "doc-1", Category = "won", Score = 20 }),
            Filter.Eq(nameof(ToolItem.Category), "pending"),
            container,
            ct: ct);

        var loserTask = RevisionRetry.ReplaceConditional(
            store, key,
            new StoredRecord<ToolItem>(new ToolItem { Id = "doc-1", Category = "lost", Score = 30 }),
            Filter.Eq(nameof(ToolItem.Category), "pending"),
            container,
            ct: ct);

        await Task.WhenAll(writerARead.Task, writerBRead.Task);
        releaseWrites.SetResult();

        var won = await winnerTask;
        var lost = await loserTask;
        (won ^ lost).Should().BeTrue("exactly one concurrent conditional write must win");
        var winningCategory = won ? "won" : "lost";
        var stored = await store.Read(key, container, ct);
        stored!.Entity.Category.Should().Be(winningCategory);

        // Race 2: non-conflicting concurrent update bumps revision once; second writer retries and succeeds.
        store.OnRead = null;
        var conflictRemaining = 1;
        store.InjectBeforeFirstCas = async () =>
        {
            if (Interlocked.Exchange(ref conflictRemaining, 0) == 1)
                await store.Write(key, new StoredRecord<ToolItem>(new ToolItem { Id = "doc-1", Category = winningCategory, Score = 25 }), container, ct);
        };

        var retriedSuccess = await RevisionRetry.ReplaceConditional(
            store, key,
            new StoredRecord<ToolItem>(new ToolItem { Id = "doc-1", Category = winningCategory, Score = 99 }),
            Filter.Eq(nameof(ToolItem.Category), winningCategory),
            container,
            ct: ct);

        retriedSuccess.Should().BeTrue();
        (await store.Read(key, container, ct))!.Entity.Score.Should().Be(99);
    }

    [Fact]
    public void EntityJsonSerialization_CreateOptions_composes_contributors_in_deterministic_order()
    {
        var applied = new List<string>();
        var contributors = new IDataJsonConverterContributor[]
        {
            new MarkerContributor("z-later", 20, new MarkerConverter("20-z", applied)),
            new MarkerContributor("b-tie", 10, new MarkerConverter("10-b", applied)),
            new MarkerContributor("a-tie", 10, new MarkerConverter("10-a", applied)),
        };

        var options = EntityJsonSerialization.CreateOptions(contributors);
        options.IsReadOnly.Should().BeTrue();

        var tags = options.Converters.OfType<MarkerConverter>().Select(static c => c.Tag).ToArray();
        tags.Should().Equal("10-a", "10-b", "20-z");
    }

    [Fact]
    public async Task FailureMap_on_StoreProfile_classifies_store_failures_and_derives_problem_words_consistently()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await KoanIntegrationHost.Configure()
            .ConfigureServices(services => services.AddKoan())
            .Start(ct);

        var map = new FailureMap()
            .For<FaultyPrimitiveStore.NativeStoreException>(
                static ex => [ex.Code],
                ("UNIQUE_VIOLATION", new FailureMeaning(AdapterFailureKind.Conflict, DataFailureKind.UniqueConflict)),
                ("CROSS_TENANT", new FailureMeaning(AdapterFailureKind.Forbidden, DataFailureKind.CrossScope)),
                ("DEADLOCK", AdapterFailureKind.Transient),
                ("TIMED_OUT", AdapterFailureKind.Timeout));

        var profile = new StoreProfile(singleWriterProcess: true, memoryResident: true, failures: map);
        var binding = host.Services.GetRequiredService<SourceBindings>().For(typeof(ToolItem));
        var inner = new InMemoryAdapterFactory().Create<ToolItem, string>(host.Services, binding);
        var store = new FaultyPrimitiveStore(inner);
        var path = new PrimitivePath<ToolItem, string>(binding, store, profile);
        var op = DataOperationContext.Capture(DataSubjectScope.Empty, "fault-probe", false, null, TimeProvider.System, ct);

        store.NextException = new FaultyPrimitiveStore.NativeStoreException("UNIQUE_VIOLATION");
        var uniqueEx = (await FluentActions.Invoking(() => path.Upsert(op, StoreCall.None, new ToolItem { Id = "u1" }, ct))
            .Should().ThrowAsync<UniqueValueConflictException>()).Which;
        uniqueEx.InnerException.Should().BeNull("unique violation must withhold store error");
        DataFailure.ProblemWord(uniqueEx.Failure.Kind, uniqueEx.Failure.DataKind).Should().Be("unique-value");
        uniqueEx.Failure.CommitOutcome.Should().Be(DataCommitOutcome.NotCommitted);
        uniqueEx.Failure.Retry.Should().Be(DataRetryDisposition.Never);
        uniqueEx.Failure.Replay.Should().Be(DataReplayDisposition.Never);

        store.NextException = new FaultyPrimitiveStore.NativeStoreException("CROSS_TENANT");
        await FluentActions.Invoking(() => path.Upsert(op, StoreCall.None, new ToolItem { Id = "u2" }, ct))
            .Should().ThrowAsync<CrossScopeWriteException>();
        DataFailure.ProblemWord(AdapterFailureKind.Forbidden, DataFailureKind.CrossScope).Should().Be("cross-scope");

        store.NextException = new FaultyPrimitiveStore.NativeStoreException("DEADLOCK");
        var transientRead = (await FluentActions.Invoking(() => path.Get(op, "u1", ct))
            .Should().ThrowAsync<AdapterFailureException>()).Which;
        transientRead.Kind.Should().Be(AdapterFailureKind.Transient);
        transientRead.NativeCode.Should().Be("DEADLOCK");
        transientRead.RetrySafe.Should().BeTrue("transient reads are safe to retry");
        transientRead.NodeId.Should().Be(binding.Node.Id);

        store.NextException = new FaultyPrimitiveStore.NativeStoreException("TIMED_OUT");
        var timeoutWrite = (await FluentActions.Invoking(() => path.Upsert(op, StoreCall.None, new ToolItem { Id = "u3" }, ct))
            .Should().ThrowAsync<AdapterFailureException>()).Which;
        timeoutWrite.Kind.Should().Be(AdapterFailureKind.Timeout);
        timeoutWrite.RetrySafe.Should().BeFalse("write timeout has unknown commit outcome");

        store.NextException = new InvalidOperationException("unmapped");
        await FluentActions.Invoking(() => path.Get(op, "u1", ct))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("unmapped");
    }

    private static void UpdatePeak(ref int peak, int candidate)
    {
        int current;
        while (candidate > (current = Volatile.Read(ref peak)))
        {
            if (Interlocked.CompareExchange(ref peak, candidate, current) == current) break;
        }
    }

    private sealed class EqualityOnlySpelling : IFilterSpelling<Func<ToolItem, bool>>
    {
        public List<object?> CapturedValues { get; } = [];

        public FilterSupport Support { get; } = FilterSupport.Of(
            scalar: [FilterOperator.Eq],
            collection: [],
            nestedPaths: false,
            ignoreCase: false) with { SupportsNegation = false };

        public Func<ToolItem, bool> And(IReadOnlyList<Func<ToolItem, bool>> operands)
            => item => operands.All(pred => pred(item));

        public Func<ToolItem, bool> Or(IReadOnlyList<Func<ToolItem, bool>> operands)
            => item => operands.Any(pred => pred(item));

        public Func<ToolItem, bool> Not(Func<ToolItem, bool> operand)
            => item => !operand(item);

        public Func<ToolItem, bool> Eq(FilterField field, object? value, bool ignoreCase)
        {
            CapturedValues.Add(value);
            return item =>
            {
                var actual = typeof(ToolItem).GetProperty(field.Path.Segments[0])!.GetValue(item);
                return Equals(actual, value);
            };
        }
    }

    private sealed class SetAndNullSpelling : IFilterSpelling<Func<ToolItem, bool>>
    {
        public FilterSupport Support { get; } = FilterSupport.Of(
            scalar: [FilterOperator.Eq, FilterOperator.Ne, FilterOperator.In, FilterOperator.Nin],
            collection: [],
            nestedPaths: false,
            ignoreCase: false) with { SupportsNegation = true };

        public Func<ToolItem, bool> And(IReadOnlyList<Func<ToolItem, bool>> operands)
            => item => operands.All(pred => pred(item));

        public Func<ToolItem, bool> Or(IReadOnlyList<Func<ToolItem, bool>> operands)
            => item => operands.Any(pred => pred(item));

        public Func<ToolItem, bool> Not(Func<ToolItem, bool> operand)
            => item => !operand(item);

        public Func<ToolItem, bool> Eq(FilterField field, object? value, bool ignoreCase)
            => item => Equals(typeof(ToolItem).GetProperty(field.Path.Segments[0])!.GetValue(item), value);

        public Func<ToolItem, bool> Ne(FilterField field, object? value, bool ignoreCase)
            => item => !Equals(typeof(ToolItem).GetProperty(field.Path.Segments[0])!.GetValue(item), value);

        public Func<ToolItem, bool> In(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
            => item =>
            {
                var actual = typeof(ToolItem).GetProperty(field.Path.Segments[0])!.GetValue(item);
                return actual is not null && values.Contains(actual);
            };

        public Func<ToolItem, bool> Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
            => item =>
            {
                var actual = typeof(ToolItem).GetProperty(field.Path.Segments[0])!.GetValue(item);
                return actual is null || !values.Contains(actual);
            };
    }

    private sealed class StubIndexScopeContributor(string id, int order, IReadOnlyList<string> fields) : IIndexScopeContributor
    {
        public int Order => order;
        public string Id => id;
        public IReadOnlyList<string> LeadingFields(Type entityType, bool isUniqueIndex)
            => entityType == typeof(IndexedToolEntity) && isUniqueIndex ? fields : [];
    }

    private sealed class RevisionedMemoryStore(IDataStore<ToolItem, string> inner)
        : IDataStore<ToolItem, string>, IRevisionedWrite<ToolItem, string>
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, long> _revs = new(StringComparer.Ordinal);
        private long _seq;

        public Func<Task>? OnRead { get; set; }
        public Func<Task>? InjectBeforeFirstCas { get; set; }

        public Task<StoredRecord<ToolItem>?> Read(RecordKey<string> key, ContainerName container, CancellationToken ct = default)
            => inner.Read(key, container, ct);

        public async Task Write(RecordKey<string> key, StoredRecord<ToolItem> record, ContainerName container, CancellationToken ct = default)
        {
            await inner.Write(key, record, container, ct);
            lock (_gate) _revs[key.Text] = ++_seq;
        }

        public async Task<bool> Remove(RecordKey<string> key, ContainerName container, CancellationToken ct = default)
        {
            var removed = await inner.Remove(key, container, ct);
            if (removed) lock (_gate) _revs.Remove(key.Text);
            return removed;
        }

        public IAsyncEnumerable<StoredRecord<ToolItem>> Scan(ScanRequest request, ContainerName container, CancellationToken ct = default)
            => inner.Scan(request, container, ct);

        public Task<long?> Clear(ContainerName container, CancellationToken ct = default)
        {
            lock (_gate) _revs.Clear();
            return inner.Clear(container, ct);
        }

        public async Task<RevisionedRecord<ToolItem>?> ReadWithRevision(
            RecordKey<string> key, ContainerName container, CancellationToken ct = default)
        {
            RevisionedRecord<ToolItem>? result;
            lock (_gate)
            {
                var row = inner.Read(key, container, ct).GetAwaiter().GetResult();
                result = row is null ? null : new RevisionedRecord<ToolItem>(row, _revs.GetValueOrDefault(key.Text).ToString());
            }
            if (OnRead is not null) await OnRead();
            return result;
        }

        public async Task<bool> ReplaceIfRevision(
            RecordKey<string> key, StoredRecord<ToolItem> record, string expectedRevision, ContainerName container, CancellationToken ct = default)
        {
            if (InjectBeforeFirstCas is not null) await InjectBeforeFirstCas();
            lock (_gate)
            {
                if (_revs.GetValueOrDefault(key.Text).ToString() != expectedRevision) return false;
                inner.Write(key, record, container, ct).GetAwaiter().GetResult();
                _revs[key.Text] = ++_seq;
                return true;
            }
        }

        public async Task<bool> RemoveIfRevision(
            RecordKey<string> key, string expectedRevision, ContainerName container, CancellationToken ct = default)
        {
            lock (_gate)
            {
                if (_revs.GetValueOrDefault(key.Text).ToString() != expectedRevision) return false;
                _revs.Remove(key.Text);
            }
            return await inner.Remove(key, container, ct);
        }
    }

    private sealed class MarkerContributor(string id, int order, JsonConverter converter) : IDataJsonConverterContributor
    {
        public int Order => order;
        public string Id => id;
        public IEnumerable<JsonConverter> Converters => [converter];
    }

    private sealed class MarkerConverter(string tag, List<string> log) : JsonConverter<DateTimeOffset>
    {
        public string Tag => tag;
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.GetDateTimeOffset();
        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
        {
            log.Add(tag);
            writer.WriteStringValue(value);
        }
    }

    private sealed class FaultyPrimitiveStore(IDataStore<ToolItem, string> inner) : IDataStore<ToolItem, string>
    {
        public sealed class NativeStoreException(string code) : Exception($"Native store fault: {code}")
        {
            public string Code { get; } = code;
        }

        public Exception? NextException { get; set; }

        public Task<StoredRecord<ToolItem>?> Read(RecordKey<string> key, ContainerName container, CancellationToken ct = default)
        {
            ThrowIfPending();
            return inner.Read(key, container, ct);
        }

        public Task Write(RecordKey<string> key, StoredRecord<ToolItem> record, ContainerName container, CancellationToken ct = default)
        {
            ThrowIfPending();
            return inner.Write(key, record, container, ct);
        }

        public Task<bool> Remove(RecordKey<string> key, ContainerName container, CancellationToken ct = default)
        {
            ThrowIfPending();
            return inner.Remove(key, container, ct);
        }

        public IAsyncEnumerable<StoredRecord<ToolItem>> Scan(ScanRequest request, ContainerName container, CancellationToken ct = default)
        {
            ThrowIfPending();
            return inner.Scan(request, container, ct);
        }

        public Task<long?> Clear(ContainerName container, CancellationToken ct = default)
        {
            ThrowIfPending();
            return inner.Clear(container, ct);
        }

        private void ThrowIfPending()
        {
            var ex = NextException;
            NextException = null;
            if (ex is not null) throw ex;
        }
    }
}
