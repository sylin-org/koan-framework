using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core.Failures;
using Koan.Data.Core.Model;
using Koan.Tests.Data.Core.Support;

namespace Koan.Tests.Data.Core.Specs;

public sealed class BootstrapImportAndMutateOrInsertSpec
{
    private enum Stage { Draft, Active, Retired }

    private sealed class BootstrapRecord : Entity<string>
    {
        [Identifier] public override string Id { get; set; } = default!;
        public Stage Stage { get; set; }
        [Version] public long Version { get; set; }
        public DateTimeOffset ImportedAt { get; set; }
        public string Label { get; set; } = "";
    }

    [Storage(ReadOnly = true)]
    private sealed class ReadOnlyRecord : Entity<string>
    {
        public string Name { get; set; } = "";
    }

    private sealed class VersionedCounter : Entity<string>
    {
        [Identifier] public override string Id { get; set; } = default!;
        public int Count { get; set; }
        public string Watermark { get; set; } = "v0";
        [Version] public long Version { get; set; }
    }

    private sealed class WorkflowItem : Entity<string>
    {
        [Identifier] public override string Id { get; set; } = default!;
        public Stage Stage { get; set; }
        public int Hits { get; set; }
        [Version] public long Version { get; set; }
    }

    private static Task<DataCoreRuntimeFixture> Boot() => DataCoreRuntimeFixture.CreateAsync(configureServices: _ =>
    {
        BootstrapRecord.Lifecycle.States(r => r.Stage, sm => sm
            .Initial(Stage.Draft).On("activate", Stage.Draft, Stage.Active).On("retire", Stage.Active, Stage.Retired));
        WorkflowItem.Lifecycle.States(w => w.Stage, sm => sm
            .Initial(Stage.Draft).On("approve", Stage.Draft, Stage.Active));
    });

    [Fact]
    public async Task Import_preserves_non_initial_state_and_version_while_refusing_readonly_storage()
    {
        await using var runtime = await Boot();
        using var scope = EntityContext.With(adapter: "inmemory", partition: $"import-{Guid.CreateVersion7():n}");
        var stamp = new DateTimeOffset(2025, 6, 1, 12, 0, 0, TimeSpan.Zero);

        var imported = await BootstrapRecord.Import([
            new BootstrapRecord { Id = "b-1", Stage = Stage.Retired, Version = 7, ImportedAt = stamp, Label = "legacy-a" },
            new BootstrapRecord { Id = "b-2", Stage = Stage.Active, Version = 12, ImportedAt = stamp, Label = "legacy-b" }
        ]);
        imported.Should().Be(2);
        var r1 = (await BootstrapRecord.Get("b-1"))!;
        r1.Stage.Should().Be(Stage.Retired);
        r1.Version.Should().Be(7);
        r1.ImportedAt.Should().Be(stamp);
        var r2 = (await BootstrapRecord.Get("b-2"))!;
        r2.Stage.Should().Be(Stage.Active);
        r2.Version.Should().Be(12);

        Func<Task> readOnlyImport = () => ReadOnlyRecord.Import([new ReadOnlyRecord { Id = "ro-1", Name = "blocked" }]);
        await readOnlyImport.Should().ThrowAsync<StorageReadOnlyException>();
    }

    [Fact]
    public async Task Concurrent_MutateOrInsert_converges_without_lost_increments_and_SetIfDifferent_skips_unchanged_write()
    {
        await using var runtime = await Boot();
        using var scope = EntityContext.With(adapter: "inmemory", partition: $"moi-{Guid.CreateVersion7():n}");

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, 16).Select(_ => Task.Run(async () =>
        {
            await start.Task;
            return await VersionedCounter.MutateOrInsert(
                "c-race",
                id => new VersionedCounter { Id = id, Count = 0, Watermark = "v0" },
                m => m.Inc(c => c.Count));
        })).ToArray();
        start.SetResult();
        await Task.WhenAll(tasks);

        var converged = (await VersionedCounter.Get("c-race"))!;
        converged.Count.Should().Be(16);
        converged.Version.Should().Be(16);

        var skipped = (await VersionedCounter.Mutate("c-race", m => m.SetIfDifferent(c => c.Watermark, "v0")))!;
        skipped.Version.Should().Be(16);
        (await VersionedCounter.Get("c-race"))!.Version.Should().Be(16);

        var bumped = (await VersionedCounter.Mutate("c-race",
            m => m.When(c => c.Count == 16, inner => inner.SetIfDifferent(c => c.Watermark, "v1"))))!;
        bumped.Watermark.Should().Be("v1");
        bumped.Version.Should().Be(17);
    }

    [Fact]
    public async Task Empty_partition_routes_Remove_Transition_and_Mutate_to_base_container_inside_other_partition()
    {
        await using var runtime = await Boot();
        using var adapter = EntityContext.Adapter("inmemory");

        await new WorkflowItem { Id = "w-1", Stage = Stage.Draft, Hits = 1 }.Save("");
        await new WorkflowItem { Id = "w-2", Stage = Stage.Draft, Hits = 1 }.Save("");

        using (EntityContext.Partition("other"))
        {
            await new WorkflowItem { Id = "w-1", Stage = Stage.Draft, Hits = 100 }.Save();
            await new WorkflowItem { Id = "w-2", Stage = Stage.Draft, Hits = 200 }.Save();

            await WorkflowItem.Mutate("w-1", "", m => m.Inc(w => w.Hits));
            await WorkflowItem.Transition("w-1", "approve", partition: "");
            (await WorkflowItem.Remove("w-2", "")).Should().BeTrue();

            var other1 = (await WorkflowItem.Get("w-1"))!;
            other1.Hits.Should().Be(100);
            other1.Stage.Should().Be(Stage.Draft);
            (await WorkflowItem.Get("w-2")).Should().NotBeNull();
        }

        var base1 = (await WorkflowItem.Get("w-1", ""))!;
        base1.Hits.Should().Be(2);
        base1.Stage.Should().Be(Stage.Active);
        (await WorkflowItem.Get("w-2", "")).Should().BeNull();
    }
}
