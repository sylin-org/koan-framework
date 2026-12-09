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

        bool hasBulk;
        var probeHost = await SharedHost();
        using (probeHost.Enter())
        {
            var caps = ResolveCapabilities<LargeIdentitySets.PlainBulkDoc, string>(probeHost.Services);
            hasBulk = caps.BulkRead || caps.BulkWrite || caps.BulkRemove;
        }

        if (hasBulk)
            await AssertBulkFallbackParity();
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
    {
        RequireBackingStore();
        bool includeColumns;

        var probeHost = await SharedHost();
        using (probeHost.Enter())
        {
            var caps = ResolveCapabilities<SetMemberDoc, Guid>(probeHost.Services);
            includeColumns = caps.ColumnsLayout;
        }

        if (includeColumns)
        {
            // Typed-column Map<T> entries pin explicit physical table names and refuse ambient partitions.
            await using var host = await Boot(DeclaredBounds.SmallLimit, SetMembershipConvergence.Declare);
            await SetMembershipConvergence.AssertConverges(
                host.Services,
                offsetColumns: true,
                clockColumns: true,
                includeColumns: true,
                requirePushdown: false,
                includeLarge: false,
                onlyLarge: false);
        }
        else
        {
            // A statement's parameter limit is declared small, so sets just past it prove what sets of thousands would.
            await using var host = await Boot(DeclaredBounds.SmallLimit);
            using var lease = Lease(NewPartition("set-membership"));
            await SetMembershipConvergence.AssertConverges(
                host.Services,
                includeColumns: false,
                requirePushdown: false,
                includeLarge: false,
                onlyLarge: false);
        }

        {
            await using var hiddenHost = await Boot(DeclaredBounds.SmallLimit, HideOptionalStoreCapabilities);
            using var lease = Lease(NewPartition("set-membership-hidden"));
            await SetMembershipConvergence.AssertConverges(
                hiddenHost.Services,
                includeColumns: false,
                requirePushdown: false,
                includeLarge: false,
                onlyLarge: false);
        }
    }

    [Fact]
    public async Task CollectionSetConvergence_matches_per_member_has()
    {
        RequireBackingStore();

        // A statement's parameter limit is declared small, so lists just past it prove what lists of thousands would.
        await using (var host = await Boot(DeclaredBounds.SmallLimit))
        using (Lease(NewPartition("collection-set")))
        {
            foreach (var note in await CollectionSetConvergence.AssertConverges(
                         host.Services,
                         doublesCompareExactly: true,
                         requirePushdown: false,
                         includeLarge: false,
                         onlyLarge: false))
            {
                Output.WriteLine(note);
            }
        }

        {
            await using var hiddenHost = await Boot(DeclaredBounds.SmallLimit, HideOptionalStoreCapabilities);
            using var lease = Lease(NewPartition("collection-set-hidden"));
            foreach (var note in await CollectionSetConvergence.AssertConverges(
                         hiddenHost.Services,
                         doublesCompareExactly: true,
                         requirePushdown: false,
                         includeLarge: false,
                         onlyLarge: false))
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

        var host = await SharedHost();
        using (host.Enter())
        using (Lease(NewPartition("identity-seek")))
        {
            await IdentitySeekConvergence.AssertKeyedStreamsFollowStoreOrder();
            await IdentitySeekConvergence.AssertDeletesDuringReadSkipNothing();
            await IdentitySeekConvergence.AssertInsertsDuringReadRepeatNothing();
            await IdentitySeekConvergence.AssertStreamAndRemoveVisitsEveryRow();
        }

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
