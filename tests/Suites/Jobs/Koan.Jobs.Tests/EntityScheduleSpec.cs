#nullable enable
using System;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Data.Core;
using Koan.Data.Core.Infrastructure;
using Koan.Data.Core.Model;
using Koan.Data.Core.Querying;
using Koan.Jobs.TestKit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Jobs.Tests;

public sealed class EntityScheduleSpec
{
    public sealed class SyncItem : Entity
    {
        public string Label { get; set; } = "";
        public bool NeedsSync { get; set; }
        public int SyncCount { get; set; }
    }

    public class Asset : Entity
    {
        public bool Due { get; set; }

        public sealed class Video : Asset;
    }

    private sealed class SweepDependency
    {
        public int Invocations { get; set; }
    }

    [Fact]
    public async Task Entity_Schedule_Every_interval_queries_filtered_entities_and_respects_TimeProvider()
    {
        await using var host = await JobsHarness.StartInMemory(declare: () => SyncItem.Schedule.Every(
            TimeSpan.FromMinutes(5),
            where: item => item.NeedsSync,
            action: async (item, ct) =>
            {
                item.SyncCount++;
                item.NeedsSync = false;
                await item.Save(ct);
            },
            batchSize: 2));

        await new SyncItem { Id = "s1", Label = "one", NeedsSync = true }.Save();
        await new SyncItem { Id = "s2", Label = "two", NeedsSync = true }.Save();
        await new SyncItem { Id = "s3", Label = "three", NeedsSync = false }.Save();

        await host.TriggerDue();

        (await SyncItem.Get("s1"))!.SyncCount.Should().Be(1);
        (await SyncItem.Get("s1"))!.NeedsSync.Should().BeFalse();
        (await SyncItem.Get("s2"))!.SyncCount.Should().Be(1);
        (await SyncItem.Get("s3"))!.SyncCount.Should().Be(0);

        // Re-mark s1 as needing sync; advancing less than 5 minutes must not fire yet
        var s1 = (await SyncItem.Get("s1"))!;
        s1.NeedsSync = true;
        await s1.Save();

        host.Advance(TimeSpan.FromMinutes(3));
        await host.TriggerDue();
        (await SyncItem.Get("s1"))!.SyncCount.Should().Be(1);

        // Advancing past 5 minutes triggers the second sweep
        host.Advance(TimeSpan.FromMinutes(2.1));
        await host.TriggerDue();
        (await SyncItem.Get("s1"))!.SyncCount.Should().Be(2);
    }

    [Fact]
    public async Task Entity_Schedule_Every_cron_uses_scoped_DI_and_TimeProvider()
    {
        var tracker = new SweepDependency();
        await using var host = await JobsHarness.StartInMemory(
            configureServices: services => services.AddSingleton(tracker),
            declare: () => SyncItem.Schedule.Every("0 * * * *", (sp, ct) =>
            {
                var dep = sp.GetRequiredService<SweepDependency>();
                dep.Invocations++;
                return Task.CompletedTask;
            }));

        // First TriggerDue establishes the cron baseline without firing immediately.
        await host.TriggerDue();
        tracker.Invocations.Should().Be(0);

        // Advancing 30 minutes is still before the top of the hour.
        host.Advance(TimeSpan.FromMinutes(30));
        await host.TriggerDue();
        tracker.Invocations.Should().Be(0);

        // Advancing past the top of the hour triggers the cron callback.
        host.Advance(TimeSpan.FromMinutes(31));
        await host.TriggerDue();
        tracker.Invocations.Should().Be(1);
    }

    /// <summary>
    /// A schedule reads through the Entity stream. A variant's stream is its root's stream with the variant's membership and
    /// filter applied by Koan (R86, card RW4), so a variant schedule runs on the variant's due rows.
    /// </summary>
    [Fact]
    public async Task Entity_Schedule_Every_over_a_variant_runs_on_the_variants_due_rows()
    {
        var ran = new List<string>();
        await using var host = await JobsHarness.StartInMemory(declare: () => Asset.Video.Schedule.Every(
            TimeSpan.FromMinutes(5),
            where: video => video.Due,
            action: (video, _) =>
            {
                ran.Add(video.Id);
                return Task.CompletedTask;
            }));

        await new Asset.Video { Id = "v1", Due = true }.Save();
        await new Asset.Video { Id = "v2", Due = false }.Save();

        await host.TriggerDue();

        ran.Should().Equal(["v1"], "the schedule reads the variant's rows that match its filter, and no other");
    }

    [Fact]
    public void Entity_Schedule_Every_with_no_composing_host_is_refused()
    {
        var act = () => SyncItem.Schedule.Every(TimeSpan.FromMinutes(5), _ => Task.CompletedTask);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("SyncItem.Schedule.Every must be declared while Koan is composing the application*");
    }
}
