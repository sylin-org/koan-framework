using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Testing.Integration;

namespace Koan.Tests.Data.Core.Specs.Hosting;

/// <summary>
/// T4: there is no process-wide host. Hosts started at the same time in their own flows, with no explicit entry, each
/// see only their own: they write the same Entity type, read back only their own rows, and one keeps working after the
/// other stops. Under the old process-default host the last host started owned every flow, and this failed.
/// </summary>
public sealed class ParallelHostsSpec
{
    [Fact]
    public async Task Hosts_started_at_once_each_read_only_their_own_rows_and_outlive_each_other()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstStopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var first = Task.Run(async () =>
        {
            using var flow = AppHost.OpenFlow();
            await using (var host = await KoanIntegrationHost.Configure().ConfigureServices(s => s.AddKoan()).Start())
            {
                firstStarted.SetResult();
                await secondStarted.Task;

                await Write("first");
                (await Ids()).Should().BeEquivalentTo(["first-1", "first-2"]);
                AppHost.Current.Should().BeSameAs(host.Services);
            }

            firstStopped.SetResult();
        });

        var second = Task.Run(async () =>
        {
            using var flow = AppHost.OpenFlow();
            await using var host = await KoanIntegrationHost.Configure().ConfigureServices(s => s.AddKoan()).Start();
            secondStarted.SetResult();
            await firstStarted.Task;

            await Write("second");
            await firstStopped.Task;

            (await Ids()).Should().BeEquivalentTo(["second-1", "second-2"], "the other host stopping takes nothing from this one");
            await new ParallelNote { Id = "second-3" }.Save();
            (await ParallelNote.Get("second-3")).Should().NotBeNull();
        });

        await Task.WhenAll(first, second);
    }

    private static async Task Write(string owner)
    {
        await new ParallelNote { Id = $"{owner}-1" }.Save();
        await new ParallelNote { Id = $"{owner}-2" }.Save();
    }

    private static async Task<IReadOnlyList<string>> Ids() =>
        (await ParallelNote.All()).Select(note => note.Id).ToList();

    private sealed class ParallelNote : Entity;
}
