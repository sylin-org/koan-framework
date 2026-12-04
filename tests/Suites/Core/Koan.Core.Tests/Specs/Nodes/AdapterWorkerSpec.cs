using Koan.Core.Failures;
using Koan.Core.Nodes;
using Microsoft.Extensions.Time.Testing;

namespace Koan.Tests.Core.Unit.Specs.Nodes;

/// <summary>
/// The worker of core layer 5.9: it starts once, a stop drains within its bound, what it owns is disposed last taken
/// first, and its state is on its node.
/// </summary>
public sealed class AdapterWorkerSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_worker_asked_to_stop_drains_within_its_bound_and_reports_stopped()
    {
        var time = new FakeTimeProvider();
        using var graph = new AdapterGraph(time);
        var node = graph.Declare(new NodeDeclaration("spec:worker", "spec"));
        var disposed = new List<string>();
        using var worker = new StubbornWorker(time, node, disposed);

        await worker.StartAsync(Ct);
        await worker.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        var stopping = worker.StopAsync(Ct);
        node.Status.State.Should().Be(NodeState.Inactive);
        node.Status.Reason.Should().Be(AdapterReason.Stopping);
        stopping.IsCompleted.Should().BeFalse("the work ignores its token, so the stop waits for the bound");

        time.Advance(worker.Drain);
        await stopping.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        node.Status.State.Should().Be(NodeState.Inactive);
        node.Status.Reason.Should().Be(AdapterReason.Stopping);
        node.Status.Message.Should().Be("Stopped.");
        disposed.Should().Equal(["consumer", "connection"], "what is taken last is disposed first");
    }

    [Fact]
    public async Task A_worker_starts_once_and_a_cooperative_stop_ends_without_waiting_for_the_bound()
    {
        var time = new FakeTimeProvider();
        using var worker = new CountingWorker(time);

        await worker.StartAsync(Ct);
        await worker.StartAsync(Ct);
        await worker.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await worker.StopAsync(Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct);

        worker.Runs.Should().Be(1);
    }

    [Fact]
    public async Task A_worker_whose_work_fails_makes_its_node_unavailable()
    {
        var time = new FakeTimeProvider();
        using var graph = new AdapterGraph(time);
        var node = graph.Declare(new NodeDeclaration("spec:failing", "spec"));
        using var worker = new FailingWorker(time, node);

        await worker.StartAsync(Ct);
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        node.Status.State.Should().Be(NodeState.Unavailable);
        node.Status.Correction.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task A_worker_whose_drain_times_out_still_disposes_owned_resources_and_reports_stopped()
    {
        var time = new FakeTimeProvider();
        using var graph = new AdapterGraph(time);
        var node = graph.Declare(new NodeDeclaration("spec:timeout-worker", "spec"));
        var disposed = new List<string>();
        using var worker = new StubbornWorker(time, node, disposed);

        await worker.StartAsync(Ct);
        await worker.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), Ct);

        using var callerCts = new CancellationTokenSource();
        var stopping = worker.StopAsync(callerCts.Token);
        await callerCts.CancelAsync();

        await stopping.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        disposed.Should().Equal(["consumer", "connection"]);
        node.Status.State.Should().Be(NodeState.Inactive);
        node.Status.Message.Should().Be("Stopped.");
    }

    private sealed class StubbornWorker : AdapterWorker
    {
        private readonly TaskCompletionSource _never = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public StubbornWorker(TimeProvider time, AdapterNode node, List<string> disposed)
            : base(time, TimeSpan.FromSeconds(3), node)
        {
            Own(new Named("connection", disposed));
            Own(new Named("consumer", disposed));
        }

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task Work(CancellationToken stopping)
        {
            Entered.TrySetResult();
            return _never.Task;
        }
    }

    private sealed class CountingWorker(TimeProvider time) : AdapterWorker(time, TimeSpan.FromMinutes(1))
    {
        private int _runs;

        public int Runs => Volatile.Read(ref _runs);

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task Work(CancellationToken stopping)
        {
            Interlocked.Increment(ref _runs);
            Entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, stopping);
        }
    }

    private sealed class FailingWorker(TimeProvider time, AdapterNode node) : AdapterWorker(time, TimeSpan.FromSeconds(1), node)
    {
        protected override async Task Work(CancellationToken stopping)
        {
            await Task.Yield();
            throw new TimeoutException("The broker did not answer.");
        }
    }

    private sealed class Named(string name, List<string> disposed) : IDisposable
    {
        public void Dispose()
        {
            lock (disposed) disposed.Add(name);
        }
    }
}
