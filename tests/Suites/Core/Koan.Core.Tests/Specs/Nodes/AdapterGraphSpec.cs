using Koan.Core;
using Koan.Core.Diagnostics;
using Koan.Core.Failures;
using Koan.Core.Infrastructure;
using Koan.Core.Logging;
using Koan.Core.Nodes;
using Koan.Core.Observability.Health;
using Koan.Core.Routes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Tests.Core.Unit.Specs.Nodes;

/// <summary>
/// The node graph through a real <c>AddKoan()</c> host: a node's state reaches health and facts through the one
/// projection, readiness counts required nodes only, a recheck moves a node and its dependents, and one run serves
/// every caller that arrives while it is in flight.
/// </summary>
public sealed class AdapterGraphSpec
{
    [Fact]
    public async Task Unreachable_route_makes_the_node_unavailable_and_its_dependent_not_ready_until_a_recheck()
    {
        var store = new SwitchProbe(reachable: false);
        await using var host = await Start(
            new NodeDeclaration("data:store", "data") { Route = "test://store", Probe = store, Timeout = TimeSpan.FromSeconds(5) },
            new NodeDeclaration("data:cache", "data")
            {
                Required = true,
                Dependencies = [NodeDependency.On("data:store")],
                Timeout = TimeSpan.FromSeconds(5)
            });
        var graph = host.Services.GetRequiredService<AdapterGraph>();
        var storeNode = graph.Node("data:store");
        var cacheNode = graph.Node("data:cache");

        await Until(() => cacheNode.Status.State == NodeState.Unavailable);

        storeNode.Required.Should().BeTrue("a required node makes what it depends on required");
        storeNode.Status.State.Should().Be(NodeState.Unavailable);
        storeNode.Status.Reason.Should().Be(AdapterReason.Unreachable);
        cacheNode.Status.Reason.Should().Be(AdapterReason.MissingDependency);
        graph.IsReady.Should().BeFalse();

        var health = host.Services.GetRequiredService<IHealthAggregator>().GetSnapshot();
        health.Overall.Should().Be(HealthStatus.Unhealthy);
        var sample = health.Components.Single(c => c.Component == AdapterGraph.HealthComponentPrefix + "data:store");
        sample.Facts!["state"].Should().Be("unavailable");
        sample.Facts["reason"].Should().Be(nameof(AdapterReason.Unreachable));

        var fact = NodeFact(host, "data:store");
        fact.State.Should().Be(KoanFactState.Rejected);
        fact.ReasonCode.Should().Be(nameof(AdapterReason.Unreachable));
        fact.Correction.Should().NotBeNullOrWhiteSpace();

        await FluentActions.Awaiting(() => cacheNode.Ready().AsTask())
            .Should().ThrowAsync<NodeNotReadyException>();

        store.Reachable = true;
        await storeNode.Recheck();
        await Until(() => cacheNode.Status.State == NodeState.Ready);

        storeNode.Status.State.Should().Be(NodeState.Ready);
        graph.IsReady.Should().BeTrue();
        NodeFact(host, "data:store").State.Should().Be(KoanFactState.Healthy);
        host.Services.GetRequiredService<IHealthAggregator>().GetSnapshot().Overall
            .Should().NotBe(HealthStatus.Unhealthy);
    }

    [Fact]
    public async Task Callers_that_arrive_while_a_run_is_in_flight_share_it()
    {
        var step = new HeldStep();
        await using var host = await Start(new NodeDeclaration("ai:held", "ai")
        {
            Required = true,
            Steps = [step],
            Timeout = TimeSpan.FromSeconds(10)
        });
        var node = host.Services.GetRequiredService<AdapterGraph>().Node("ai:held");

        await step.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var first = node.Ready().AsTask();
        var second = node.Ready().AsTask();
        step.Release.TrySetResult();
        await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(5));

        step.Runs.Should().Be(1, "the startup run and both first uses are one run");
        node.Status.State.Should().Be(NodeState.Ready);
    }

    [Fact]
    public async Task Stopping_the_host_waits_for_a_step_still_running_even_one_that_ignores_its_token()
    {
        var step = new HeldStep { IgnoresToken = true };
        await using var host = await Start(new NodeDeclaration("data:held", "data")
        {
            Steps = [step],
            Timeout = TimeSpan.FromSeconds(10)
        });
        await step.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var stopping = host.Stop();
        await Task.Delay(TimeSpan.FromMilliseconds(100));
        stopping.IsCompleted.Should().BeFalse("the step is still at work on what the host is about to dispose");

        step.Release.TrySetResult();
        await stopping.WaitAsync(TimeSpan.FromSeconds(5));
        step.Returned.Should().BeTrue();
    }

    [Fact]
    public async Task Degraded_optional_node_leaves_the_host_ready_and_shows_in_the_startup_report()
    {
        await using var host = await Start(new NodeDeclaration("vector:optional", "vector")
        {
            Steps = [new DegradingStep()]
        });
        var graph = host.Services.GetRequiredService<AdapterGraph>();
        var node = graph.Node("vector:optional");

        await Until(() => node.Status.State == NodeState.Degraded);

        node.Required.Should().BeFalse();
        graph.IsReady.Should().BeTrue();
        host.Services.GetRequiredService<IHealthAggregator>().GetSnapshot().Overall
            .Should().NotBe(HealthStatus.Unhealthy);

        var facts = host.Services.GetRequiredService<IKoanRuntimeFacts>().Current;
        var reported = KoanStartupFactView.Compile(facts).Nodes.Should()
            .ContainSingle(f => f.Subject == "vector:optional").Which;
        reported.State.Should().Be(KoanFactState.Degraded);
        reported.Correction.Should().Be(DegradingStep.Correction);
    }

    [Fact]
    public async Task First_use_throws_what_the_failing_step_threw_and_runs_again_next_time()
    {
        var step = new ThrowingStep();
        await using var host = await Start(new NodeDeclaration("data:sheet", "data") { Steps = [step] });
        var node = host.Services.GetRequiredService<AdapterGraph>().Node("data:sheet");
        await Until(() => node.Status.State == NodeState.Unavailable);

        await FluentActions.Awaiting(() => node.Ready().AsTask())
            .Should().ThrowAsync<FormatException>().WithMessage(ThrowingStep.Said);
        node.Status.Message.Should().Contain(ThrowingStep.Said);

        step.Fails = false;
        await node.Ready();
        node.Status.State.Should().Be(NodeState.Ready);
    }

    private static KoanFact NodeFact(RunningHost host, string id)
        => host.Services.GetRequiredService<IKoanRuntimeFacts>().Current.Facts
            .Single(f => f.Code == Constants.Diagnostics.Codes.NodeStatus && f.Subject == id);

    private static async Task<RunningHost> Start(params NodeDeclaration[] declarations)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["Koan:BackgroundServices:Enabled"] = "false";
        foreach (var declaration in declarations) builder.Services.AddSingleton(declaration);
        builder.Services.AddKoan();
        var host = builder.Build();
        await host.StartAsync();
        return new RunningHost(host);
    }

    private sealed class RunningHost(IHost host) : IAsyncDisposable
    {
        public IServiceProvider Services => host.Services;

        public Task Stop() => host.StopAsync();

        public async ValueTask DisposeAsync()
        {
            await host.StopAsync();
            if (host is IAsyncDisposable disposable) await disposable.DisposeAsync();
            else host.Dispose();
        }
    }

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition()) await Task.Delay(TimeSpan.FromMilliseconds(10), timeout.Token);
    }

    private sealed class SwitchProbe(bool reachable) : IAdapterProbe
    {
        public volatile bool Reachable = reachable;

        public ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
            => ValueTask.FromResult(Reachable
                ? ProbeResult.Reached("answered")
                : ProbeResult.Failed(AdapterReason.Unreachable, $"Nothing answers at {route}.", "Start the store."));
    }

    private sealed class HeldStep : IInitializationStep
    {
        private int _runs;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Runs => Volatile.Read(ref _runs);
        public bool IgnoresToken { get; init; }
        public volatile bool Returned;
        public InitializationTier Tier => InitializationTier.Validate;
        public int Order => 0;
        public string Id => "spec.held";

        public async ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct)
        {
            Interlocked.Increment(ref _runs);
            Entered.TrySetResult();
            await (IgnoresToken ? Release.Task : Release.Task.WaitAsync(ct));
            Returned = true;
            return StepVerdict.Fine;
        }
    }

    private sealed class ThrowingStep : IInitializationStep
    {
        public const string Said = "The sheet has no header row.";
        public volatile bool Fails = true;
        public InitializationTier Tier => InitializationTier.Validate;
        public int Order => 0;
        public string Id => "spec.throwing";

        public ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct)
            => Fails ? throw new FormatException(Said) : ValueTask.FromResult(StepVerdict.Fine);
    }

    private sealed class DegradingStep : IInitializationStep
    {
        public const string Correction = "Create the index.";
        public InitializationTier Tier => InitializationTier.Verify;
        public int Order => 0;
        public string Id => "spec.degrade";

        public ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct)
            => ValueTask.FromResult(StepVerdict.Degraded(AdapterReason.MissingDependency, "No index; scans instead.", Correction));
    }
}
