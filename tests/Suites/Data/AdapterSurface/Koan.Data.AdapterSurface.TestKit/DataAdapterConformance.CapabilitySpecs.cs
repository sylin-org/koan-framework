using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core;
using Koan.Data.Core.Querying;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Koan.Data.AdapterSurface.TestKit;

public abstract partial class DataAdapterConformance<TFixture>
{
    [Fact]
    public async Task BulkIdentitySets_reads_and_removes_scoped_and_unscoped()
    {
        const int FastBulkCount = 250;
        RequireBackingStore();
        await using (await Boot(LargeIdentitySets.Declare))
        {
            await LargeIdentitySets.AssertUnscoped(FastBulkCount);
            await LargeIdentitySets.AssertScoped(FastBulkCount);
        }

        bool isPrimitive;
        bool hasBulk;
        var probeHost = await SharedHost();
        using (probeHost.Enter())
        {
            var caps = ResolveCapabilities<LargeIdentitySets.PlainBulkDoc, string>(probeHost.Services);
            isPrimitive = caps.Primitive;
            hasBulk = caps.BulkRead || caps.BulkWrite || caps.BulkRemove;
        }

        if (isPrimitive && hasBulk)
            await AssertBulkFallbackParity();
    }

    [Fact]
    [Trait("Tier", "Scale")]
    public async Task LargeIdentitySets_reads_and_removes_beyond_parameter_limits()
    {
        RequireBackingStore();
        await using (await Boot(LargeIdentitySets.Declare))
        {
            await LargeIdentitySets.AssertUnscoped();
            await LargeIdentitySets.AssertScoped();
        }
    }

    private async Task AssertBulkFallbackParity()
    {
        var ids = Enumerable.Range(0, 25).Select(static i => $"parity-{i:D2}").ToArray();
        IReadOnlyList<string?> nativeRead;
        int nativeRemoved;
        var nativeHost = await SharedHost();
        using (nativeHost.Enter())
        using (Lease(NewPartition("bulk-parity-native")))
        {
            var docs = ids.Select(static (id, i) => new ConformancePartitionDoc { Id = id, Sequence = i }).ToArray();
            (await ConformancePartitionDoc.UpsertMany(docs)).Should().Be(docs.Length);
            var lookup = ids.Reverse().Append("missing-id").ToArray();
            nativeRead = (await ConformancePartitionDoc.Get(lookup)).Select(static d => d?.Id).ToArray();
            nativeRemoved = await ConformancePartitionDoc.Remove(lookup);
        }

        await using (var hiddenHost = await Boot(HideOptionalStoreCapabilities))
        using (Lease(NewPartition("bulk-parity-hidden")))
        {
            var hiddenCaps = ResolveCapabilities<ConformancePartitionDoc, string>(hiddenHost.Services);
            hiddenCaps.BulkRead.Should().BeFalse();
            hiddenCaps.BulkWrite.Should().BeFalse();
            hiddenCaps.BulkRemove.Should().BeFalse();

            var docs = ids.Select(static (id, i) => new ConformancePartitionDoc { Id = id, Sequence = i }).ToArray();
            (await ConformancePartitionDoc.UpsertMany(docs)).Should().Be(docs.Length);
            var lookup = ids.Reverse().Append("missing-id").ToArray();
            var hiddenRead = (await ConformancePartitionDoc.Get(lookup)).Select(static d => d?.Id).ToArray();
            hiddenRead.Should().Equal(nativeRead);
            (await ConformancePartitionDoc.Remove(lookup)).Should().Be(nativeRemoved);
        }
    }

    [Fact]
    public async Task SetMembershipConvergence_matches_member_by_member_eq()
        => await RunSetMembershipConvergence(includeLarge: false, onlyLarge: false);

    [Fact]
    [Trait("Tier", "Scale")]
    public async Task SetMembershipConvergence_scale_large_sets()
        => await RunSetMembershipConvergence(includeLarge: true, onlyLarge: true);

    private async Task RunSetMembershipConvergence(bool includeLarge, bool onlyLarge)
    {
        RequireBackingStore();
        bool isPrimitive;
        bool includeColumns;
        bool requirePushdown;

        var probeHost = await SharedHost();
        using (probeHost.Enter())
        {
            var caps = ResolveCapabilities<SetMemberDoc, Guid>(probeHost.Services);
            isPrimitive = caps.Primitive;
            includeColumns = caps.ColumnsLayout;
            requirePushdown = !caps.Primitive
                && caps.Query
                && caps.FilterExecution.Kind == FilterExecutionKind.Native
                && caps.FilterSupport.ScalarOperators.Contains(FilterOperator.In)
                && caps.FilterSupport.ScalarOperators.Contains(FilterOperator.Nin);
        }

        if (includeColumns)
        {
            // Typed-column Map<T> entries pin explicit physical table names and refuse ambient partitions.
            await using var host = await Boot(SetMembershipConvergence.Declare);
            await SetMembershipConvergence.AssertConverges(
                host.Services,
                offsetColumns: true,
                clockColumns: true,
                includeColumns: true,
                requirePushdown: requirePushdown,
                includeLarge: includeLarge,
                onlyLarge: onlyLarge);
        }
        else
        {
            var host = await SharedHost();
            using var hostScope = host.Enter();
            using var lease = Lease(NewPartition(onlyLarge ? "set-membership-scale" : "set-membership"));
            await SetMembershipConvergence.AssertConverges(
                host.Services,
                includeColumns: false,
                requirePushdown: requirePushdown,
                includeLarge: includeLarge,
                onlyLarge: onlyLarge);
        }

        if (isPrimitive)
        {
            await using var hiddenHost = await Boot(HideOptionalStoreCapabilities);
            using var lease = Lease(NewPartition(onlyLarge ? "set-membership-scale-hidden" : "set-membership-hidden"));
            await SetMembershipConvergence.AssertConverges(
                hiddenHost.Services,
                includeColumns: false,
                requirePushdown: false,
                includeLarge: includeLarge,
                onlyLarge: onlyLarge);
        }
    }

    [Fact]
    public async Task CollectionSetConvergence_matches_per_member_has()
        => await RunCollectionSetConvergence(includeLarge: false, onlyLarge: false);

    [Fact]
    [Trait("Tier", "Scale")]
    public async Task CollectionSetConvergence_scale_large_sets()
        => await RunCollectionSetConvergence(includeLarge: true, onlyLarge: true);

    private async Task RunCollectionSetConvergence(bool includeLarge, bool onlyLarge)
    {
        RequireBackingStore();
        bool isPrimitive;

        var host = await SharedHost();
        using (host.Enter())
        using (Lease(NewPartition(onlyLarge ? "collection-set-scale" : "collection-set")))
        {
            var caps = ResolveCapabilities<ListMemberDoc, string>(host.Services);
            isPrimitive = caps.Primitive;
            var requirePushdown = !caps.Primitive
                && caps.Query
                && caps.FilterExecution.Kind == FilterExecutionKind.Native
                && caps.FilterSupport.CollectionOperators.Contains(FilterOperator.HasAny)
                && caps.FilterSupport.CollectionOperators.Contains(FilterOperator.HasAll)
                && caps.FilterSupport.CollectionOperators.Contains(FilterOperator.HasNone);

            foreach (var note in await CollectionSetConvergence.AssertConverges(
                         host.Services,
                         doublesCompareExactly: true,
                         requirePushdown: requirePushdown,
                         includeLarge: includeLarge,
                         onlyLarge: onlyLarge))
            {
                Output.WriteLine(note);
            }
        }

        if (isPrimitive)
        {
            await using var hiddenHost = await Boot(HideOptionalStoreCapabilities);
            using var lease = Lease(NewPartition(onlyLarge ? "collection-set-scale-hidden" : "collection-set-hidden"));
            foreach (var note in await CollectionSetConvergence.AssertConverges(
                         hiddenHost.Services,
                         doublesCompareExactly: true,
                         requirePushdown: false,
                         includeLarge: includeLarge,
                         onlyLarge: onlyLarge))
            {
                Output.WriteLine(note);
            }
        }
    }

    [Fact(DisplayName = "DATA-0150/unique/Adapter: one value is accepted in two tenants and refused twice in one")]
    public async Task UniqueIndexTenancy_is_unique_per_tenant()
    {
        RequireBackingStore();
        ConformanceTenancy.Segmented = true;
        try
        {
            await using var host = await Boot();
            using var lease = Lease(NewPartition("unique"));
            var caps = ResolveCapabilities<ConformanceMember, string>(host.Services);

            using (ConformanceTenancy.Use("acme")) await new ConformanceMember { Email = "a@x.test" }.Save();
            using (ConformanceTenancy.Use("globex")) await new ConformanceMember { Email = "a@x.test" }.Save();

            if (caps.IndexStore)
            {
                using (ConformanceTenancy.Use("acme"))
                {
                    await AssertUniqueConflict(() => new ConformanceMember { Email = "a@x.test" }.Save());
                    (await ConformanceMember.All()).Should().ContainSingle();
                }
                using (ConformanceTenancy.Use("globex")) (await ConformanceMember.All()).Should().ContainSingle();
                return;
            }

            // Legacy stores before Phase 3 may enforce unique indexes without implementing IIndexStore yet;
            // stores with no unique-index guarantee proceed without throwing while preserving tenant isolation.
            var threwConflict = false;
            using (ConformanceTenancy.Use("acme"))
            {
                try
                {
                    await new ConformanceMember { Email = "a@x.test" }.Save();
                }
                catch (UniqueValueConflictException conflict)
                {
                    threwConflict = true;
                    AssertConflictContract(conflict);
                }
            }

            if (threwConflict)
            {
                using (ConformanceTenancy.Use("acme")) (await ConformanceMember.All()).Should().ContainSingle();
                using (ConformanceTenancy.Use("globex")) (await ConformanceMember.All()).Should().ContainSingle();
            }
            else
            {
                using (ConformanceTenancy.Use("acme")) (await ConformanceMember.All()).Should().HaveCount(2);
                using (ConformanceTenancy.Use("globex")) (await ConformanceMember.All()).Should().ContainSingle();
            }
        }
        finally
        {
            ConformanceTenancy.Segmented = false;
        }
    }

    [Fact(DisplayName = "DATA-0150/migration/Adapter: an existing global unique index is kept, reported, and dropped without losing a guarantee")]
    public async Task UniqueIndexTenancy_migrates_existing_global_unique_index()
    {
        RequireBackingStore();
        var partition = NewPartition("migrate");
        try
        {
            ConformanceTenancy.Segmented = false;
            bool enforcesUnique;
            bool claimsIndexStore;
            await using (var unsegmentedHost = await Boot())
            using (Lease(partition))
            {
                claimsIndexStore = ResolveCapabilities<ConformanceMember, string>(unsegmentedHost.Services).IndexStore;
                await new ConformanceMember { Email = "seed@x.test" }.Save();
                try
                {
                    await new ConformanceMember { Email = "seed@x.test" }.Save();
                    enforcesUnique = false;
                }
                catch (UniqueValueConflictException conflict)
                {
                    AssertConflictContract(conflict);
                    enforcesUnique = true;
                }
            }

            if (!enforcesUnique)
            {
                claimsIndexStore.Should().BeFalse("a store claiming IIndexStore must enforce declared unique indexes");
                ConformanceTenancy.Segmented = true;
                await using (await Boot())
                using (Lease(partition))
                {
                    using (ConformanceTenancy.Use("acme")) await new ConformanceMember { Email = "a@x.test" }.Save();
                    using (ConformanceTenancy.Use("globex")) await new ConformanceMember { Email = "a@x.test" }.Save();
                    using (ConformanceTenancy.Use("acme"))
                        (await ConformanceMember.All()).Select(static m => m.Email).Should().Equal("a@x.test");
                    using (ConformanceTenancy.Use("globex"))
                        (await ConformanceMember.All()).Select(static m => m.Email).Should().Equal("a@x.test");
                }
                return;
            }

            ConformanceTenancy.Segmented = true;
            var logs = new CapturingLoggerProvider();
            await using var host = await Boot(services => services.AddSingleton<ILoggerProvider>(logs));
            var atStart = logs.Warnings.Count;
            using var _ = Lease(partition);
            using (ConformanceTenancy.Use("acme")) await new ConformanceMember { Email = "a@x.test" }.Save();

            using (ConformanceTenancy.Use("acme")) await AssertUniqueConflict(() => new ConformanceMember { Email = "a@x.test" }.Save());
            using (ConformanceTenancy.Use("globex")) await AssertUniqueConflict(() => new ConformanceMember { Email = "a@x.test" }.Save());

            var report = logs.Warnings.Skip(atStart).Should().ContainSingle(entry =>
                    entry.Message.Contains("global unique index", StringComparison.Ordinal))
                .Which;
            Output.WriteLine(report.Message);
            report.State.Should().ContainKey("Index");

            await DropReportedIndex(report.State);
            using (ConformanceTenancy.Use("globex")) await new ConformanceMember { Email = "a@x.test" }.Save();
            using (ConformanceTenancy.Use("acme")) await AssertUniqueConflict(() => new ConformanceMember { Email = "a@x.test" }.Save());
            using (ConformanceTenancy.Use("globex")) await AssertUniqueConflict(() => new ConformanceMember { Email = "a@x.test" }.Save());
            using (ConformanceTenancy.Use("acme")) (await ConformanceMember.All()).Should().ContainSingle();
            using (ConformanceTenancy.Use("globex")) (await ConformanceMember.All()).Should().ContainSingle();
        }
        finally
        {
            ConformanceTenancy.Segmented = false;
        }
    }

    [Fact]
    public async Task IdentitySeekConvergence_streams_consistently_across_writes()
    {
        RequireBackingStore();
        bool isPrimitive;
        bool boundedPaging;

        var host = await SharedHost();
        using (host.Enter())
        using (Lease(NewPartition("identity-seek")))
        {
            var caps = ResolveCapabilities<SeekText, string>(host.Services);
            isPrimitive = caps.Primitive;
            boundedPaging = caps.BoundedPaging;

            if (isPrimitive || boundedPaging)
            {
                await IdentitySeekConvergence.AssertKeyedStreamsFollowStoreOrder();
                await IdentitySeekConvergence.AssertDeletesDuringReadSkipNothing();
                await IdentitySeekConvergence.AssertInsertsDuringReadRepeatNothing();
                await IdentitySeekConvergence.AssertStreamAndRemoveVisitsEveryRow();
            }
            else
            {
                var returned = false;
                Func<Task> act = async () =>
                {
                    await foreach (var _ in Data<SeekText, string>.AllStream(batchSize: 2))
                    {
                        returned = true;
                        break;
                    }
                };
                await act.Should().ThrowAsync<QueryStreamRejectedException>();
                returned.Should().BeFalse();
                return;
            }
        }

        if (isPrimitive)
        {
            await using var hiddenHost = await Boot(HideOptionalStoreCapabilities);
            using var lease = Lease(NewPartition("identity-seek-hidden"));
            await IdentitySeekConvergence.AssertKeyedStreamsFollowStoreOrder();
        }
    }

    private static async Task AssertUniqueConflict(Func<Task> save)
    {
        var refused = (await save.Should().ThrowAsync<UniqueValueConflictException>()).Which;
        AssertConflictContract(refused);
    }

    private static void AssertConflictContract(UniqueValueConflictException refused)
    {
        refused.Failure.DataKind.Should().Be(DataFailureKind.UniqueConflict);
        refused.InnerException.Should().BeNull("the store's error names the index that refused the value");
        refused.Message.Should().NotContainAny("tenant", "acme", "globex", "IX_", "__koan", "a@x.test");
    }
}
