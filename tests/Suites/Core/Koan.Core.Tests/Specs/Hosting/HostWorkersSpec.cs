using Koan.Core;
using Koan.Core.Diagnostics;
using Koan.Core.Hosting.Workers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Tests.Core.Unit.Specs.Hosting;

/// <summary>
/// A periodic worker reaches the host only through its gate, and each host reads its own worker switch: two hosts in
/// one process, one with workers on and one off, never see each other's decision.
/// </summary>
public sealed class HostWorkersSpec
{
    [Fact]
    public async Task Two_hosts_in_one_process_each_honour_their_own_worker_switch()
    {
        await using var on = await Start(enabled: true);
        await using var off = await Start(enabled: false);

        var running = on.Services.GetRequiredService<WorkerProbe>();
        await Until(() => running.Started);
        running.Constructed.Should().Be(1);

        var held = off.Services.GetRequiredService<WorkerProbe>();
        held.Constructed.Should().Be(0, "a held worker is never constructed");
        held.Started.Should().BeFalse();

        WorkersFact(on).Summary.Should().StartWith("on").And.Contain(nameof(TickWorker));
        WorkersFact(off).Summary.Should().StartWith("off").And.Contain("held: ").And.Contain(nameof(TickWorker));
        WorkersFact(off).Correction.Should().Contain(KoanWorkersOptions.EnabledKey);
    }

    [Fact]
    public async Task A_held_worker_stays_drivable_as_its_singleton()
    {
        await using var off = await Start(enabled: false);

        var worker = off.Services.GetRequiredService<TickWorker>();
        await worker.StartAsync(CancellationToken.None);

        off.Services.GetRequiredService<WorkerProbe>().Started.Should().BeTrue();
        off.Services.GetServices<IHostedService>().OfType<TickWorker>()
            .Should().BeEmpty("the worker reaches the host lifecycle only through its gate");
    }

    private static KoanFact WorkersFact(RunningHost host)
        => host.Services.GetRequiredService<IKoanRuntimeFacts>().Current.Facts
            .Single(f => f.Code == "koan.hosting.workers");

    private static async Task<RunningHost> Start(bool enabled)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration[KoanWorkersOptions.EnabledKey] = enabled ? "true" : "false";
        builder.Services.AddSingleton<WorkerProbe>();
        builder.Services.AddKoanWorker<TickWorker>();
        builder.Services.AddKoan();
        var host = builder.Build();
        await host.StartAsync();
        return new RunningHost(host);
    }

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition()) await Task.Delay(TimeSpan.FromMilliseconds(10), timeout.Token);
    }

    private sealed class WorkerProbe
    {
        private int _constructed;
        private volatile bool _started;

        public int Constructed => Volatile.Read(ref _constructed);
        public bool Started => _started;
        public void Construct() => Interlocked.Increment(ref _constructed);
        public void Start() => _started = true;
    }

    private sealed class TickWorker : IHostedService
    {
        private readonly WorkerProbe _probe;

        public TickWorker(WorkerProbe probe)
        {
            _probe = probe;
            probe.Construct();
        }

        public Task StartAsync(CancellationToken cancellationToken)
        {
            _probe.Start();
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class RunningHost(IHost host) : IAsyncDisposable
    {
        public IServiceProvider Services => host.Services;

        public async ValueTask DisposeAsync()
        {
            await host.StopAsync();
            if (host is IAsyncDisposable disposable) await disposable.DisposeAsync();
            else host.Dispose();
        }
    }
}
