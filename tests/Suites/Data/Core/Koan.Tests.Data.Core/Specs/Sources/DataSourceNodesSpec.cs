using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core.Readiness;
using Microsoft.Extensions.Options;

namespace Koan.Tests.Data.Core.Specs.Sources;

/// <summary>
/// A source's targets are child nodes of the source's node: one run per target however many callers ask, success
/// answered without a run, a failure run again on the next use and thrown as the step threw it, a rolled-back target
/// proven again, children bounded least recently used first, and a source whose targets fail shown as degraded.
/// </summary>
public sealed class DataSourceNodesSpec
{
    [Fact]
    public async Task Concurrent_callers_share_one_run_and_success_is_kept()
    {
        var nodes = Nodes();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;

        async Task Validate(CancellationToken _)
        {
            Interlocked.Increment(ref calls);
            started.TrySetResult();
            await release.Task;
        }

        var first = nodes.Ready(Plan(), "customers", Validate).AsTask();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = nodes.Ready(Plan(), "customers", Validate).AsTask();
        release.TrySetResult();
        await Task.WhenAll(first, second);
        await nodes.Ready(Plan(), "customers", Validate);

        calls.Should().Be(1);
    }

    [Fact]
    public async Task Caller_cancellation_detaches_without_cancelling_the_run()
    {
        var nodes = Nodes();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runToken = CancellationToken.None;

        async Task Validate(CancellationToken token)
        {
            runToken = token;
            started.TrySetResult();
            await release.Task.WaitAsync(token);
        }

        var survivor = nodes.Ready(Plan(), "customers", Validate).AsTask();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var caller = new CancellationTokenSource();
        var detached = nodes.Ready(Plan(), "customers", Validate, ct: caller.Token).AsTask();
        caller.Cancel();

        await FluentActions.Awaiting(() => detached).Should().ThrowAsync<OperationCanceledException>();
        survivor.IsCompleted.Should().BeFalse();
        runToken.IsCancellationRequested.Should().BeFalse();
        release.TrySetResult();
        await survivor;
    }

    [Fact]
    public async Task A_failure_is_thrown_as_the_step_threw_it_and_the_next_use_runs_again()
    {
        var nodes = Nodes();
        var calls = 0;

        Task Validate(CancellationToken _) => Interlocked.Increment(ref calls) == 1
            ? Task.FromException(new InvalidOperationException("the table has no key column"))
            : Task.CompletedTask;

        await FluentActions.Awaiting(() => nodes.Ready(Plan(), "customers", Validate).AsTask())
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("the table has no key column");
        await nodes.Ready(Plan(), "customers", Validate);

        calls.Should().Be(2);
    }

    [Fact]
    public async Task Provisioning_creates_once_then_validates_once_and_is_kept()
    {
        var nodes = Nodes();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<string>();

        async Task Provision(CancellationToken _)
        {
            lock (order) order.Add("provision");
            started.TrySetResult();
            await release.Task;
        }

        Task Validate(CancellationToken _)
        {
            lock (order) order.Add("validate");
            return Task.CompletedTask;
        }

        var first = nodes.Ready(Plan(), "customers", Validate, Provision).AsTask();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = nodes.Ready(Plan(), "customers", Validate, Provision).AsTask();
        release.TrySetResult();
        await Task.WhenAll(first, second);
        await nodes.Ready(Plan(), "customers", Validate, Provision);

        order.Should().Equal("provision", "validate");
    }

    [Fact]
    public async Task Provisioning_policy_rejects_before_any_work()
    {
        var nodes = Nodes();
        var calls = 0;
        var external = Plan(StorageLifecycle.External, DataSourceAccess.ReadWrite);

        await FluentActions.Awaiting(() => nodes.Ready(external, "customers",
                _ => { calls++; return Task.CompletedTask; },
                _ => { calls++; return Task.CompletedTask; }).AsTask())
            .Should().ThrowAsync<DataSourcePolicyException>();
        calls.Should().Be(0);
    }

    [Fact]
    public async Task A_forgotten_target_is_proven_again()
    {
        var nodes = Nodes();
        var calls = 0;
        Task Validate(CancellationToken _) { Interlocked.Increment(ref calls); return Task.CompletedTask; }

        await nodes.Ready(Plan(), "customers", Validate);
        nodes.Forget(Plan(), "customers");
        await nodes.Ready(Plan(), "customers", Validate);

        calls.Should().Be(2);
    }

    [Fact]
    public async Task Graphs_are_host_isolated()
    {
        var calls = 0;
        Task Validate(CancellationToken _) { Interlocked.Increment(ref calls); return Task.CompletedTask; }

        await Nodes().Ready(Plan(), "customers", Validate);
        await Nodes().Ready(Plan(), "customers", Validate);

        calls.Should().Be(2);
    }

    [Fact]
    public async Task A_full_source_keeps_the_targets_in_use_and_forgets_the_least_recently_used()
    {
        var nodes = Nodes(capacity: 4);
        var proven = new List<string>();
        Func<CancellationToken, Task> Validate(string target) => _ => { proven.Add(target); return Task.CompletedTask; };

        foreach (var target in new[] { "hot", "b", "c", "d" })
            await nodes.Ready(Plan(), target, Validate(target));
        await nodes.Ready(Plan(), "hot", Validate("hot"));   // the first one proven is in use
        await nodes.Ready(Plan(), "e", Validate("e"));       // admitting past the bound evicts one

        proven.Clear();
        await nodes.Ready(Plan(), "hot", Validate("hot"));
        await nodes.Ready(Plan(), "b", Validate("b"));
        proven.Should().Equal(["b"], "the target in use stays proven; the least recently used one is proven again");
    }

    [Fact]
    public async Task A_source_with_a_failing_target_shows_degraded_until_the_target_serves_or_is_forgotten()
    {
        var nodes = Nodes();
        var broken = true;
        Task Orders(CancellationToken _) => broken
            ? Task.FromException(new InvalidOperationException("the orders table has no key column"))
            : Task.CompletedTask;
        Task Customers(CancellationToken _) => Task.CompletedTask;

        await nodes.Ready(Plan(), "customers", Customers);
        var source = nodes.Source(Plan());
        source.Status.State.Should().Be(NodeState.Ready);

        await FluentActions.Awaiting(() => nodes.Ready(Plan(), "orders", Orders).AsTask())
            .Should().ThrowAsync<InvalidOperationException>();
        source.Status.State.Should().Be(NodeState.Degraded, "a source whose target cannot serve must not look healthy");
        source.Status.Message.Should().Contain("orders").And.Contain("no key column");
        source.Status.Correction.Should().NotBeNullOrWhiteSpace();
        await nodes.Ready(Plan(), "customers", Customers);   // the other targets still serve

        broken = false;
        await nodes.Ready(Plan(), "orders", Orders);
        source.Status.State.Should().Be(NodeState.Ready);

        broken = true;
        nodes.Forget(Plan(), "orders");
        await FluentActions.Awaiting(() => nodes.Ready(Plan(), "orders", Orders).AsTask())
            .Should().ThrowAsync<InvalidOperationException>();
        source.Status.State.Should().Be(NodeState.Degraded);
        nodes.Forget(Plan(), "orders");
        source.Status.State.Should().Be(NodeState.Ready, "a forgotten target no longer shows on its source");
    }

    [Fact]
    public async Task Host_shutdown_cancels_the_run_and_the_waiter_learns_why()
    {
        var graph = new AdapterGraph(TimeProvider.System);
        var nodes = new DataSourceNodes(graph);
        var observed = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);

        var waiting = nodes.Ready(Plan(), "customers", async token =>
        {
            observed.TrySetResult(token);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        }).AsTask();
        var token = await observed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        graph.Dispose();

        (await FluentActions.Awaiting(() => waiting).Should().ThrowAsync<NodeNotReadyException>())
            .Which.Reason.Should().Be(AdapterReason.Stopping);
        token.IsCancellationRequested.Should().BeTrue();
    }

    private static DataSourceNodes Nodes(int capacity = 4096) =>
        new(new AdapterGraph(TimeProvider.System),
            Options.Create(new DataRuntimeOptions { ReadinessCacheEntries = capacity }));

    private static DataSourcePlan Plan(
        StorageLifecycle lifecycle = StorageLifecycle.Managed,
        DataSourceAccess access = DataSourceAccess.ReadWrite) =>
        new("Default", "spy", lifecycle, access, "route", "connection");
}
