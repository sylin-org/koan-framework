using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Tests.Data.Core.Support;

namespace Koan.Tests.Data.Core.Specs;

public sealed class VersionFencedMoveAndSubPartitionSpec
{
    private sealed class VersionedDoc : Entity<string>
    {
        [Identifier]
        public override string Id { get; set; } = default!;
        public string Title { get; set; } = "";
        [Version]
        public long Version { get; set; }
    }

    [Fact]
    public async Task SubPartition_composes_segments_and_empty_Partition_escapes_to_base()
    {
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(
            extraSettings: new Dictionary<string, string?> { ["Koan:Data:Sources:Default:Adapter"] = "inmemory" });
        var ct = TestContext.Current.CancellationToken;

        await new VersionedDoc { Id = "base-1", Title = "base" }.Save(ct);

        using (EntityContext.Partition("t1"))
        {
            EntityContext.Current!.Partition.Should().Be("t1");
            using (EntityContext.SubPartition(""))
                EntityContext.Current!.Partition.Should().Be("t1");

            using (EntityContext.SubPartition("hot"))
            {
                EntityContext.Current!.Partition.Should().Be("t1.hot");
                await new VersionedDoc { Id = "hot-1", Title = "hot" }.Save(ct);

                using (EntityContext.SubPartition("2026"))
                    EntityContext.Current!.Partition.Should().Be("t1.hot.2026");

                using (EntityContext.Partition(""))
                {
                    EntityContext.Current!.Partition.Should().BeNull();
                    (await VersionedDoc.Get("base-1", ct))!.Title.Should().Be("base");
                    (await VersionedDoc.Get("hot-1", ct)).Should().BeNull();
                }

                EntityContext.Current!.Partition.Should().Be("t1.hot");
                (await VersionedDoc.Get("hot-1", ct))!.Title.Should().Be("hot");
            }
        }

        Action whitespace = () => EntityContext.SubPartition("   ");
        Action slash = () => EntityContext.SubPartition("a/b");
        whitespace.Should().Throw<ArgumentException>();
        slash.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task GuardVersions_move_skips_newer_destination_and_preserves_mutated_source()
    {
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(
            extraSettings: new Dictionary<string, string?> { ["Koan:Data:Sources:Default:Adapter"] = "inmemory" });
        var ct = TestContext.Current.CancellationToken;

        await new VersionedDoc { Id = "newer-dest", Title = "hot-v1" }.Save("hot", ct);
        await new VersionedDoc { Id = "newer-dest", Title = "base-v1" }.Save("", ct);
        using (EntityContext.Partition(""))
            await VersionedDoc.Mutate("newer-dest", m => m.Set(d => d.Title, "base-v2"), ct);

        await new VersionedDoc { Id = "hot-mutated", Title = "hot-m1" }.Save("hot", ct);

        var result = await VersionedDoc.Move()
            .FromPartition("hot")
            .ToPartition("")
            .GuardVersions()
            .Audit(batch =>
            {
                if (batch.IsSummary) return;
                using var _ = EntityContext.Partition("hot");
                VersionedDoc.Mutate("hot-mutated", m => m.Set(d => d.Title, "hot-m2"), ct)
                    .GetAwaiter().GetResult();
            })
            .Run(ct);

        var dest = await VersionedDoc.Get("newer-dest", "", ct);
        dest!.Version.Should().Be(2);
        dest.Title.Should().Be("base-v2");
        (await VersionedDoc.Get("newer-dest", "hot", ct)).Should().BeNull();

        var kept = await VersionedDoc.Get("hot-mutated", "hot", ct);
        kept!.Version.Should().Be(2);
        kept.Title.Should().Be("hot-m2");
        result.HasConflicts.Should().BeTrue();
        result.DeletedCount.Should().Be(1);
    }

    [Fact]
    public async Task DeferOnTransactionCommit_runs_move_after_hold_commit_and_skips_on_rollback()
    {
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(
            includeSqlite: true,
            extraSettings: new Dictionary<string, string?> { ["Koan:Data:Sources:Default:Adapter"] = "sqlite" });
        var ct = TestContext.Current.CancellationToken;

        using (await EntityContext.Hold("default-refuses", ct))
        {
            Func<Task> unopted = () => VersionedDoc.Move().FromPartition("hot").ToPartition("").Run(ct);
            await unopted.Should().ThrowAsync<InvalidOperationException>();
            await EntityContext.Rollback(ct);
        }

        using (await EntityContext.Hold("commit-move", ct))
        {
            await new VersionedDoc { Id = "m1", Title = "held-commit" }.Save("hot", ct);
            var deferred = await VersionedDoc.Move().FromPartition("hot").ToPartition("").GuardVersions().DeferOnTransactionCommit().Run(ct);
            deferred.CopiedCount.Should().Be(0);
            (await VersionedDoc.Get("m1", "", ct)).Should().BeNull();
            await EntityContext.Commit(ct);
        }

        (await VersionedDoc.Get("m1", "", ct))!.Title.Should().Be("held-commit");
        (await VersionedDoc.Get("m1", "hot", ct)).Should().BeNull();

        await new VersionedDoc { Id = "m2", Title = "stay-hot" }.Save("hot", ct);
        using (await EntityContext.Hold("rollback-move", ct))
        {
            await VersionedDoc.Move().FromPartition("hot").ToPartition("").GuardVersions().DeferOnTransactionCommit().Run(ct);
            await EntityContext.Rollback(ct);
        }

        (await VersionedDoc.Get("m2", "hot", ct))!.Title.Should().Be("stay-hot");
        (await VersionedDoc.Get("m2", "", ct)).Should().BeNull();
    }
}
