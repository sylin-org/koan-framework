using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Text;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Conformance;
using Koan.Data.Core;
using Koan.Data.Core.Failures;
using Koan.Data.Core.Model;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Routing;
using Koan.Testing.Containers;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.AdapterSurface.TestKit;

public abstract partial class DataAdapterConformance<TFixture>
{
    /// <summary>The two routed sources the Database cell drives — must match <see cref="RoutedSourceSettings"/>.</summary>
    protected const string SourceA = "conformance_a";
    protected const string SourceB = "conformance_b";

    /// <summary>A source the fixture never configures — the Database fail-closed proof routes to it.</summary>
    protected const string SourceUnconfigured = "conformance_unconfigured";

    private static readonly (string Id, UnclaimedDisposition Disposition)[] IsolationModules =
    [
        (DataCapabilityIds.IsolationRowScoped, UnclaimedDisposition.Required),
        (DataCapabilityIds.IsolationContainerScoped, UnclaimedDisposition.Required),
        (DataCapabilityIds.IsolationDatabaseScoped, UnclaimedDisposition.Required),
    ];

    private static readonly (string Id, UnclaimedDisposition Disposition)[] StreamModules =
    [
        (DataCapabilityIds.QueryProviderBoundedPaging, UnclaimedDisposition.FailClosed),
    ];

    private static IReadOnlySet<string> ResolveCapIds(IServiceProvider sp, out DataCapabilities caps)
    {
        caps = ResolveCapabilities<ConformancePartitionDoc, string>(sp);
        return new HashSet<string>(caps.AllCapabilityIds(), StringComparer.Ordinal);
    }

    // ==================== Folded AODB specs ====================

    [Fact(DisplayName = "G-09/declarations/Adapter: announced isolation modes are mandatory and executable")]
    public async Task Declares_all_three_isolation_modes()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var hostScope = host.Enter();
        CapabilityConformanceGate.AssertRequiredDeclared(ResolveCapIds(host.Services, out _), IsolationModules);
    }

    [Fact(DisplayName = "B-09/provider-bounded-page/Adapter: bounded streaming realizes or fails closed")]
    public async Task Provider_bounded_streaming_realizes_or_fails_closed()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var hostScope = host.Enter();
        using var lease = Lease(NewPartition("provider-bounded-stream"));

        const int batchSize = 2;
        const string readyTitle = "stream-ready";
        const string heldTitle = "stream-held";

        var capabilityIds = ResolveCapIds(host.Services, out var capabilities);
        if (capabilities.Primitive)
        {
            capabilities.BoundedPaging.Should().BeFalse();
            await RealizeStream();
            return;
        }

        await CapabilityConformanceGate.RunCell(
            capabilityIds,
            StreamModules,
            DataCapabilityIds.QueryProviderBoundedPaging,
            realize: RealizeStream,
            failClosed: async () =>
            {
                var returnedItem = false;
                Func<Task> enumerate = async () =>
                {
                    await foreach (var _ in ConformancePartitionDoc.AllStream(batchSize: batchSize))
                    {
                        returnedItem = true;
                        break;
                    }
                };

                var rejection = (await enumerate.Should().ThrowAsync<QueryStreamRejectedException>()).Which;
                returnedItem.Should().BeFalse("an unannounced adapter must reject before returning its first item");
                rejection.EntityType.Should().Contain(nameof(ConformancePartitionDoc));
                rejection.BatchSize.Should().Be(batchSize);
            });

        async Task RealizeStream()
        {
            var idPrefix = Guid.NewGuid().ToString("N");
            var corpus = new[]
            {
                (Title: readyTitle, Flag: false, Byte: (byte)2, SignedByte: (sbyte)2, Short: (short)2, UnsignedShort: (ushort)2, Sequence: 2, Key: "05"),
                (Title: heldTitle, Flag: true, Byte: (byte)10, SignedByte: (sbyte)10, Short: (short)10, UnsignedShort: (ushort)10, Sequence: 10, Key: "04"),
                (Title: readyTitle, Flag: false, Byte: (byte)1, SignedByte: (sbyte)1, Short: (short)1, UnsignedShort: (ushort)1, Sequence: 1, Key: "03"),
                (Title: heldTitle, Flag: true, Byte: byte.MinValue, SignedByte: sbyte.MinValue, Short: short.MinValue, UnsignedShort: ushort.MinValue, Sequence: -3, Key: "02"),
                (Title: readyTitle, Flag: false, Byte: byte.MaxValue, SignedByte: sbyte.MaxValue, Short: short.MaxValue, UnsignedShort: ushort.MaxValue, Sequence: 3, Key: "01")
            };
            var saved = new List<ConformancePartitionDoc>();
            foreach (var item in corpus)
            {
                saved.Add(await new ConformancePartitionDoc
                {
                    Id = $"{idPrefix}-{item.Key}",
                    Title = item.Title,
                    Flag = item.Flag,
                    ByteValue = item.Byte,
                    SignedByteValue = item.SignedByte,
                    ShortValue = item.Short,
                    UnsignedShortValue = item.UnsignedShort,
                    Sequence = item.Sequence
                }.Save());
            }

            var expected = saved.OrderBy(static doc => doc.Id, StringComparer.Ordinal).ToList();
            var streamed = await Collect(ConformancePartitionDoc.AllStream(batchSize: batchSize));

            streamed.Should().HaveCount(expected.Count);
            streamed.Select(static doc => doc.Id).Should().Equal(expected.Select(static doc => doc.Id));
            streamed.Select(static doc => doc.Id).Should().OnlyHaveUniqueItems();

            await AssertPortableStreamOrder(saved, static doc => doc.Flag, static doc => doc.Flag, batchSize);
            await AssertPortableStreamOrder(saved, static doc => doc.ByteValue, static doc => doc.ByteValue, batchSize);
            await AssertPortableStreamOrder(saved, static doc => doc.SignedByteValue, static doc => doc.SignedByteValue, batchSize);
            await AssertPortableStreamOrder(saved, static doc => doc.ShortValue, static doc => doc.ShortValue, batchSize);
            await AssertPortableStreamOrder(saved, static doc => doc.UnsignedShortValue, static doc => doc.UnsignedShortValue, batchSize);
            await AssertPortableStreamOrder(saved, static doc => doc.Sequence, static doc => doc.Sequence, batchSize);

            var expectedReady = expected.Where(static doc => doc.Title == readyTitle).ToList();
            var filtered = await Collect(ConformancePartitionDoc.QueryStream(
                static doc => doc.Title == readyTitle,
                batchSize: batchSize,
                ct: TestContext.Current.CancellationToken));
            filtered.Select(static doc => doc.Id).Should().Equal(expectedReady.Select(static doc => doc.Id));

            var naturalCancellation = await Collect(ConformancePartitionDoc.QueryStream(
                static doc => doc.Title == readyTitle,
                TestContext.Current.CancellationToken));
            naturalCancellation.Select(static doc => doc.Id).Should().Equal(expectedReady.Select(static doc => doc.Id));
        }
    }

    [Fact(DisplayName = "B-01/polymorphic-root/Adapter: variants share one root set and preserve leaf payloads")]
    public async Task Polymorphic_variants_share_the_root_set_and_round_trip_leaf_payloads()
    {
        RequireBackingStore();
        var ct = TestContext.Current.CancellationToken;
        var partition = NewPartition("polymorphic-root");
        var familyTag = Guid.NewGuid().ToString("N");
        string animeId;

        var host = await SharedHost();
        using (host.Enter())
        using (Lease(partition))
        {
            var root = await new PolyMedia
            {
                Id = $"{familyTag}-01",
                FamilyTag = familyTag,
                Kind = "Media",
                Title = "Root title",
                SortOrder = 1
            }.Save(ct);
            PolyAnime anime = await new PolyAnime
            {
                Id = $"{familyTag}-02",
                FamilyTag = familyTag,
                Kind = "Anime",
                Title = "Anime title",
                SortOrder = 2,
                Episodes = 24
            }.Save(ct);
            PolyManga manga = await new PolyManga
            {
                Id = $"{familyTag}-03",
                FamilyTag = familyTag,
                Kind = "Manga",
                Title = "Manga title",
                SortOrder = 3,
                Volumes = 12,
                Chapters = 108
            }.Save(ct);
            animeId = anime.Id;

            var animeFromRoot = await PolyMedia.Get(anime.Id, ct);
            var hydratedAnime = animeFromRoot.Should().BeOfType<PolyAnime>().Which;
            hydratedAnime.Episodes.Should().Be(24);

            PolyAnime? animeFromLeaf = await PolyAnime.Get(anime.Id, ct);
            animeFromLeaf.Should().NotBeNull();
            animeFromLeaf!.Episodes.Should().Be(24);
            animeFromLeaf.Title.Should().Be("Anime title");

            var family = await PolyMedia.Query(media => media.FamilyTag == familyTag, ct);
            family.Should().HaveCount(3);
            family.Select(static media => media.GetType()).Should().BeEquivalentTo(
                new[] { typeof(PolyMedia), typeof(PolyAnime), typeof(PolyManga) });
            var queriedManga = family.Single(media => media.Id == manga.Id)
                .Should().BeOfType<PolyManga>().Which;
            queriedManga.Volumes.Should().Be(12);
            queriedManga.Chapters.Should().Be(108);
            (await PolyMedia.Count.Where(
                media => media.FamilyTag == familyTag,
                CountStrategy.Exact,
                ct)).Should().Be(3);
            (await PolyMedia.Count.Exact(ct)).Should().Be(
                3,
                "the unique partition must contain only this family before unfiltered paging");

            var firstPage = await PolyMedia.Page(
                1,
                2,
                sort => sort.OrderBy(media => media.SortOrder),
                ct);
            var secondPage = await PolyMedia.Page(
                2,
                2,
                sort => sort.OrderBy(media => media.SortOrder),
                ct);
            firstPage.Select(static media => media.Id).Should().Equal(root.Id, anime.Id);
            secondPage.Select(static media => media.Id).Should().Equal(manga.Id);
            firstPage[1].Should().BeOfType<PolyAnime>();
            secondPage[0].Should().BeOfType<PolyManga>();

            PolyMedia? rootTypedAnime = await PolyMedia.Get(anime.Id, ct);
            rootTypedAnime.Should().NotBeNull();
            rootTypedAnime!.Title = "Anime title after root save";
            PolyMedia resaved = await rootTypedAnime.Save(ct);
            resaved.Should().BeOfType<PolyAnime>();

            PolyAnime? animeAfterRootSave = await PolyAnime.Get(anime.Id, ct);
            animeAfterRootSave.Should().NotBeNull();
            animeAfterRootSave!.Episodes.Should().Be(24);
            animeAfterRootSave.Title.Should().Be("Anime title after root save");
        }

        if (Fixture is InMemoryFixture || Fixture is JsonFixture)
            return;

        await using var coldHost = await Boot();
        using var coldLease = Lease(partition);
        var coldRootRead = await PolyMedia.Get(animeId, ct);
        var coldAnime = coldRootRead.Should().BeOfType<PolyAnime>().Which;
        coldAnime.Episodes.Should().Be(24);
        coldAnime.Title.Should().Be("Anime title after root save");

        PolyAnime? coldTypedRead = await PolyAnime.Get(animeId, ct);
        coldTypedRead.Should().NotBeNull();
        coldTypedRead!.Episodes.Should().Be(24);
        coldTypedRead.Title.Should().Be("Anime title after root save");
    }

    [Fact(DisplayName = "G-09/row/Adapter: the managed discriminator isolates reads writes and deletes")]
    public async Task Shared_isolation_holds()
    {
        RequireBackingStore();
        await using var host = await Boot(ManagedFieldNoLeak.Declare);
        await CapabilityConformanceGate.RunCell(ResolveCapIds(host.Services, out _), IsolationModules,
            DataCapabilityIds.IsolationRowScoped,
            realize: () => ManagedFieldNoLeak.AssertNoLeak());
    }

    [Fact(DisplayName = "G-09/container/Adapter: each ambient partition resolves to an isolated container")]
    public async Task Container_isolation_holds()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var hostScope = host.Enter();
        await CapabilityConformanceGate.RunCell(ResolveCapIds(host.Services, out _), IsolationModules,
            DataCapabilityIds.IsolationContainerScoped,
            realize: async () =>
        {
            var pA = NewPartition("ca");
            var pB = NewPartition("cb");

            ConformancePartitionDoc a, b;
            using (Lease(pA)) a = await new ConformancePartitionDoc { Title = "a" }.Save();
            using (Lease(pB)) b = await new ConformancePartitionDoc { Title = "b" }.Save();

            using (Lease(pA))
            {
                (await ConformancePartitionDoc.All()).Select(d => d.Id).Should().Equal(a.Id);
                (await ConformancePartitionDoc.Get(b.Id)).Should().BeNull();
            }
            using (Lease(pB))
            {
                (await ConformancePartitionDoc.All()).Select(d => d.Id).Should().Equal(b.Id);
                (await ConformancePartitionDoc.Get(a.Id)).Should().BeNull();
            }

            const int perPartition = 15;
            var cA = NewPartition("cc");
            var cB = NewPartition("cd");
            await Task.WhenAll(
                Task.Run(async () =>
                {
                    for (var i = 0; i < perPartition; i++)
                        using (Lease(cA)) await new ConformancePartitionDoc { Title = $"a{i}" }.Save();
                }),
                Task.Run(async () =>
                {
                    for (var i = 0; i < perPartition; i++)
                        using (Lease(cB)) await new ConformancePartitionDoc { Title = $"b{i}" }.Save();
                }));

            using (Lease(cA)) (await ConformancePartitionDoc.All()).Should().HaveCount(perPartition);
            using (Lease(cB)) (await ConformancePartitionDoc.All()).Should().HaveCount(perPartition);
        });
    }

    [Fact(DisplayName = "G-09/database/Adapter: each ambient shard resolves to an isolated source")]
    public async Task Database_isolation_holds()
    {
        RequireBackingStore();
        ConformanceShardAmbient.Declare();
        await using var host = await Boot(RoutedSourceSettings());
        using var partition = Lease(NewPartition("database"));
        await CapabilityConformanceGate.RunCell(ResolveCapIds(host.Services, out _), IsolationModules,
            DataCapabilityIds.IsolationDatabaseScoped,
            realize: async () =>
        {
            ConformanceShardedDoc a, b;
            using (ConformanceShardAmbient.Use(SourceA)) a = await new ConformanceShardedDoc { Title = "from-a" }.Save();
            using (ConformanceShardAmbient.Use(SourceB)) b = await new ConformanceShardedDoc { Title = "from-b" }.Save();

            using (ConformanceShardAmbient.Use(SourceA))
            {
                (await ConformanceShardedDoc.All()).Select(d => d.Title).Should().Equal("from-a");
                (await ConformanceShardedDoc.Get(b.Id)).Should().BeNull();
            }
            using (ConformanceShardAmbient.Use(SourceB))
            {
                (await ConformanceShardedDoc.All()).Select(d => d.Title).Should().Equal("from-b");
                (await ConformanceShardedDoc.Get(a.Id)).Should().BeNull();
            }

            Func<Task> act = async () =>
            {
                using (ConformanceShardAmbient.Use(SourceUnconfigured))
                    await new ConformanceShardedDoc { Title = "nope" }.Save();
            };
            (await act.Should().ThrowAsync<InvalidOperationException>())
                .WithMessage($"*{SourceUnconfigured}*not configured*");
        });
    }

    // ==================== Mandate specs (data §9) ====================

    [Fact]
    public async Task FilterConvergence_matches_reference_evaluator()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var hostScope = host.Enter();
        using var lease = Lease(NewPartition("filter"));
        var caps = ResolveCapabilities<ConvergenceWidget, string>(host.Services);

        if (!caps.Primitive && caps.Query && caps.FilterExecution.Kind == FilterExecutionKind.Native && caps.HasFilter)
        {
            var expectsHasContains = caps.FilterSupport.CollectionOperators.Contains(FilterOperator.HasContains);
            await FilterConvergence.AssertPushesDown(host.Services, expectsHasContainsPushdown: expectsHasContains);
        }
        else
        {
            await FilterConvergence.AssertConverges();
            await FilterConvergence.AssertHasContainsConverges();
        }
    }

    [Fact]
    public async Task SortPushdownConvergence_matches_reference_sorter()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var hostScope = host.Enter();
        using var lease = Lease(NewPartition("sort"));
        var caps = ResolveCapabilities<SortedWidget, string>(host.Services);

        await SortPushdownConvergence.AssertScalarOrderingThroughPages();
        await SortPushdownConvergence.AssertPages();

        if (caps.Primitive || caps.BoundedPaging)
            await SortPushdownConvergence.AssertStreams();

        if (!caps.Primitive && caps.Query && caps.FilterExecution.Kind == FilterExecutionKind.Native)
        {
            await SortPushdownConvergence.AssertScalarOrderingConverges(host.Services);
            await SortPushdownConvergence.AssertConverges(host.Services);
            await SortPushdownConvergence.AssertNothingFallsBack(host.Services);
        }
    }

    [Fact]
    public async Task PushdownGuard_records_fallback_honestly()
    {
        RequireBackingStore();
        await using var host = await Boot();
        using var lease = Lease(NewPartition("pushdown-guard"));
        var caps = ResolveCapabilities<ConvergenceWidget, string>(host.Services);

        await ConvergenceWidget.UpsertMany(
        [
            new() { Id = "pg1", Name = "Alpha", Score = 20 },
            new() { Id = "pg2", Name = "Beta", Score = 10 },
            new() { Id = "pg3", Name = "Gamma", Score = 30 }
        ]);

        async Task RunWork()
        {
            var matched = await ConvergenceWidget.Query(static w => w.Name == "Alpha");
            matched.Select(static w => w.Id).Should().Equal("pg1");

            var page = await ConvergenceWidget.Page(1, 2, "Score");
            page.Select(static w => w.Id).Should().Equal("pg2", "pg1");
        }

        if (!caps.Primitive && caps.Query && caps.FilterExecution.Kind == FilterExecutionKind.Native && caps.HasFilter)
            await PushdownGuard.NothingFallsBack(host.Services, "ordinary equality filter and page", RunWork);
        else
            await RunWork();
    }

    [Fact]
    public async Task TemporalConvergence_round_trips_and_compares()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var hostScope = host.Enter();
        using var lease = Lease(NewPartition("temporal"));
        var caps = ResolveCapabilities<TemporalWidget, string>(host.Services);

        await TemporalConvergence.AssertConverges();
        if (caps.Persistent)
            await TemporalConvergence.AssertRoundTripAndOffsetStripped();
    }

    [Fact]
    public async Task OrdinaryValueConvergence_preserves_numbers_and_distinct_ids()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var hostScope = host.Enter();
        using var lease = Lease(NewPartition("ordinary-values"));

        await OrdinaryValueConvergence.AssertNumbersRoundTrip();
        await OrdinaryValueConvergence.AssertIdsStayDistinct();
    }

    [Fact]
    public async Task IdentityValueConvergence_matches_reference_evaluator()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var hostScope = host.Enter();
        using var lease = Lease(NewPartition("identity-values"));

        await IdentityValueConvergence.AssertConverges();
    }

    [Fact]
    public async Task DictionaryKeyConvergence_escapes_and_addresses_every_key()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var hostScope = host.Enter();
        using var lease = Lease(NewPartition("dict-keys"));
        var caps = ResolveCapabilities<MetabagProbe, string>(host.Services);

        if (!caps.Primitive && caps.Query && caps.FilterExecution.Kind == FilterExecutionKind.Native && caps.HasFilter)
            await DictionaryKeyConvergence.AssertPushesDown(host.Services);
        else
            await DictionaryKeyConvergence.AssertConverges();
    }

    [Fact]
    public async Task ScopedDeleteRace_preserves_competing_scope_row()
    {
        RequireBackingStore();
        await using var host = await Boot(ScopedDeleteRace.Declare, ScopedDeleteRace.Configure);
        await ScopedDeleteRace.AssertAtomic();
        await ScopedDeleteRace.AssertConditionalDeleteCarriesScope();
    }

    [Fact]
    public async Task ConformanceTenancy_isolates_rows_across_tenants()
    {
        RequireBackingStore();
        ConformanceTenancy.Segmented = true;
        try
        {
            await using var host = await Boot();
            using var partition = Lease(NewPartition("tenancy"));

            ConformanceMember a1, a2, g1;
            using (ConformanceTenancy.Use("acme"))
            {
                a1 = await new ConformanceMember { Email = "a1@x.test" }.Save();
                a2 = await new ConformanceMember { Email = "a2@x.test" }.Save();
            }
            using (ConformanceTenancy.Use("globex"))
            {
                g1 = await new ConformanceMember { Email = "g1@x.test" }.Save();
            }

            using (ConformanceTenancy.Use("acme"))
            {
                (await ConformanceMember.All()).Select(static m => m.Id).Should().BeEquivalentTo([a1.Id, a2.Id]);
                (await ConformanceMember.Get(g1.Id)).Should().BeNull();
                (await ConformanceMember.Count.Exact()).Should().Be(2);
                (await ConformanceMember.Query(static m => m.Email == "g1@x.test")).Should().BeEmpty();
            }

            using (ConformanceTenancy.Use("globex"))
            {
                (await ConformanceMember.All()).Select(static m => m.Id).Should().Equal(g1.Id);
                (await ConformanceMember.Get(a1.Id)).Should().BeNull();
                (await ConformanceMember.Count.Exact()).Should().Be(1);
            }

            using (ConformanceTenancy.Use("acme"))
            {
                (await ConformanceMember.Remove(a1.Id)).Should().BeTrue();
                (await ConformanceMember.Remove(g1.Id)).Should().BeFalse();
                (await ConformanceMember.All()).Select(static m => m.Id).Should().Equal(a2.Id);
            }

            using (ConformanceTenancy.Use("globex"))
            {
                (await ConformanceMember.Get(g1.Id)).Should().NotBeNull("cross-tenant remove must never touch globex");
            }
        }
        finally
        {
            ConformanceTenancy.Segmented = false;
        }
    }

    [Fact]
    public async Task FailureClassification_classifies_conflicts_and_unreachable_store()
    {
        RequireBackingStore();
        var ct = TestContext.Current.CancellationToken;

        // Leg A: insert-only duplicate conflict vs honest NotSupportedException refusal
        var sharedHost = await SharedHost();
        using (sharedHost.Enter())
        using (Lease(NewPartition("failures")))
        {
            var caps = ResolveCapabilities<ConformancePartitionDoc, string>(sharedHost.Services);
            await new ConformancePartitionDoc { Id = "dup-1", Title = "first" }.Save(ct);

            if (caps.InsertOnly)
            {
                var duplicate = await Data<ConformancePartitionDoc, string>.Insert(
                    new ConformancePartitionDoc { Id = "dup-1", Title = "second" }, ct: ct);
                duplicate.Outcome.Should().Be(MutationOutcome.Conflict);
                duplicate.CommitOutcome.Should().Be(DataCommitOutcome.NotCommitted);
            }
            else
            {
                Func<Task> unsupported = () => Data<ConformancePartitionDoc, string>.Insert(
                    new ConformancePartitionDoc { Id = "dup-1", Title = "second" }, ct: ct);
                await unsupported.Should().ThrowAsync<NotSupportedException>();
            }
        }

        // Leg B: unreachable backing store must classify as Unreachable or Timeout (never raw driver failure)
        using var unreachableCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        unreachableCts.CancelAfter(TimeSpan.FromSeconds(15));
        IntegrationHost? unreachableHost = null;
        IDisposable? unreachableScope = null;
        try
        {
            var builder = KoanIntegrationHost.Configure()
                .WithSetting("Koan:Environment", "Test");
            PointUnreachable(builder, ClosedPort(), "koan-fail-cred");
            builder.ConfigureServices(static services => services.AddKoan());
            unreachableHost = await builder.Start(unreachableCts.Token);
            unreachableScope = unreachableHost.Enter();
            _ = await ConformancePartitionDoc.Get("missing", unreachableCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Assert.Fail("Unreachable backing store did not fail within 15s (driver retry/connection timeout is unbounded).");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AdapterFailureException? classifiedException = null;
            for (var cursor = ex; cursor is not null; cursor = cursor.InnerException)
            {
                if (cursor is AdapterFailureException afe)
                {
                    classifiedException = afe;
                    break;
                }
            }

            if (classifiedException is not null)
            {
                classifiedException.Kind.Should().BeOneOf(
                    [AdapterFailureKind.Unreachable, AdapterFailureKind.Timeout],
                    $"an unreachable store failure should classify as Unreachable or Timeout, not {classifiedException.Kind}");
            }
            else if (unreachableHost is not null)
            {
                var binding = unreachableHost.Services.GetRequiredService<SourceBindings>().For(typeof(ConformancePartitionDoc));
                var context = new DataFailureContext(
                    binding.Factory.Provider,
                    binding.Source,
                    "Get",
                    DataOperationEffect.Read,
                    Dispatched: true,
                    CommitBoundaryCrossed: false);
                var classifiers = unreachableHost.Services.GetServices<IDataFailureClassifier>();
                var failuresMap = (binding.Factory as IDataStoreFactory)?.Profile.Failures;
                var matched = DataFailurePolicy.TryClassify(ex, context, failuresMap, classifiers, out var classified);
                matched.Should().BeTrue(
                    $"an unreachable store failure must classify cleanly via FailureMap or IDataFailureClassifier, but got raw {ex.GetType().Name}: {ex.Message}");
                classified.Kind.Should().BeOneOf(
                    [AdapterFailureKind.Unreachable, AdapterFailureKind.Timeout],
                    $"an unreachable store failure should classify as Unreachable or Timeout, not {classified.Kind}");
            }
            else
            {
                Assert.Fail($"Host failed against closed loopback port without AdapterFailureException: {ex.GetType().Name}: {ex.Message}");
            }
        }
        finally
        {
            unreachableScope?.Dispose();
            if (unreachableHost is not null) await unreachableHost.DisposeAsync();
        }
    }

    [Fact]
    public async Task NameLimits_respects_store_grammar_and_isolates_long_partitions()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var hostScope = host.Enter();
        var binding = host.Services.GetRequiredService<SourceBindings>().For(typeof(ConformancePartitionDoc));
        var grammar = binding.Names;

        var prefix = $"nl-{Guid.CreateVersion7():n}-" + new string('p', 64);
        var longA = $"{prefix}-alpha-branch-001";
        var longB = $"{prefix}-bravo-branch-002";

        var variantA = binding.Variants.Variant(longA).Container.Value;
        var variantB = binding.Variants.Variant(longB).Container.Value;

        variantA.Should().NotBe(variantB, "long partition names sharing a prefix must stay distinct under store grammar");
        if (grammar.MaxBytes is { } maxBytes)
        {
            Encoding.UTF8.GetByteCount(variantA).Should().BeLessThanOrEqualTo(maxBytes);
            Encoding.UTF8.GetByteCount(variantB).Should().BeLessThanOrEqualTo(maxBytes);
        }

        ConformancePartitionDoc savedA, savedB;
        using (Lease(longA)) savedA = await new ConformancePartitionDoc { Title = "long-a" }.Save();
        using (Lease(longB)) savedB = await new ConformancePartitionDoc { Title = "long-b" }.Save();

        using (Lease(longA))
        {
            (await ConformancePartitionDoc.All()).Select(static d => d.Id).Should().Equal(savedA.Id);
            (await ConformancePartitionDoc.Get(savedB.Id)).Should().BeNull();
        }
        using (Lease(longB))
        {
            (await ConformancePartitionDoc.All()).Select(static d => d.Id).Should().Equal(savedB.Id);
            (await ConformancePartitionDoc.Get(savedA.Id)).Should().BeNull();
        }
    }

    [Fact]
    public async Task ReadYourWrites_observes_mutations_immediately()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var hostScope = host.Enter();
        using var lease = Lease(NewPartition("ryw"));

        var saved = await new ConformancePartitionDoc { Title = "v1", Sequence = 1 }.Save();
        (await ConformancePartitionDoc.Get(saved.Id))?.Title.Should().Be("v1");
        (await ConformancePartitionDoc.Query(d => d.Id == saved.Id)).Select(static d => d.Id).Should().Equal(saved.Id);
        (await ConformancePartitionDoc.Count.Exact()).Should().Be(1);

        saved.Title = "v2";
        await saved.Save();
        (await ConformancePartitionDoc.Get(saved.Id))?.Title.Should().Be("v2");
        (await ConformancePartitionDoc.Query(static d => d.Title == "v2")).Select(static d => d.Id).Should().Equal(saved.Id);
        (await ConformancePartitionDoc.Query(static d => d.Title == "v1")).Should().BeEmpty();

        await saved.Remove();
        (await ConformancePartitionDoc.Get(saved.Id)).Should().BeNull();
        (await ConformancePartitionDoc.Query(d => d.Id == saved.Id)).Should().BeEmpty();
        (await ConformancePartitionDoc.Count.Exact()).Should().Be(0);

        var batch = Enumerable.Range(1, 5)
            .Select(static i => new ConformancePartitionDoc { Id = $"ryw-{i}", Title = $"row-{i}", Sequence = i })
            .ToArray();
        await ConformancePartitionDoc.UpsertMany(batch);
        var ids = batch.Select(static d => d.Id).ToArray();
        (await ConformancePartitionDoc.Get(ids)).Select(static d => d?.Id).Should().Equal(ids);
        (await ConformancePartitionDoc.Count.Exact()).Should().Be(5);

        await ConformancePartitionDoc.Remove(ids.Take(3));
        (await ConformancePartitionDoc.Get(ids)).Select(static d => d?.Id)
            .Should().Equal([null, null, null, "ryw-4", "ryw-5"]);
        (await ConformancePartitionDoc.Count.Exact()).Should().Be(2);
    }

    private static async Task<List<TEntity>> Collect<TEntity>(IAsyncEnumerable<TEntity> stream)
    {
        var items = new List<TEntity>();
        await foreach (var item in stream)
            items.Add(item);
        return items;
    }

    private static async Task AssertPortableStreamOrder<TValue>(
        IReadOnlyList<ConformancePartitionDoc> saved,
        Func<ConformancePartitionDoc, TValue> valueSelector,
        Expression<Func<ConformancePartitionDoc, TValue>> sortSelector,
        int batchSize)
    {
        var expected = saved
            .OrderBy(valueSelector, Comparer<TValue>.Default)
            .ThenBy(static doc => doc.Id, StringComparer.Ordinal)
            .Select(static doc => doc.Id)
            .ToList();
        var actual = await Collect(ConformancePartitionDoc.AllStream(
            sort => sort.OrderBy(sortSelector),
            batchSize: batchSize,
            ct: TestContext.Current.CancellationToken));

        actual.Select(static doc => doc.Id).Should().Equal(expected);
    }
}
