using Koan.Core;
using Koan.Core.Diagnostics;
using Koan.Core.Failures;
using Koan.Core.Infrastructure;
using Koan.Core.Logging;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Core.Observability.Health;
using Koan.Core.Routes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace Koan.Tests.Core.Unit.Specs.Nodes;

/// <summary>
/// The node graph through a real <c>AddKoan()</c> host: a node stores its own state, and what it shows, health and
/// facts are views of it read when asked, so they agree with the node in the same instant; readiness counts required
/// nodes only, a recheck moves a node and its dependents, and one run serves every caller that arrives while it is in
/// flight.
/// </summary>
public sealed class AdapterGraphSpec
{
    [Fact]
    public async Task Unreachable_route_makes_the_node_unavailable_and_its_dependent_not_ready_until_a_recheck()
    {
        var store = new SwitchProbe(reachable: false);
        await using var host = await Start(
            new NodeDeclaration("data:store", "data") { Route = "test://store", Owner = store, Profile = new AdapterProfile { Timeout = TimeSpan.FromSeconds(5) } },
            new NodeDeclaration("data:cache", "data")
            {
                Required = true,
                Dependencies = [NodeDependency.On("data:store")],
                Profile = new AdapterProfile { Timeout = TimeSpan.FromSeconds(5) }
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
    public async Task A_recheck_reruns_a_dependency_that_still_shows_ready_but_has_gone_away()
    {
        var store = new SwitchProbe(reachable: true);
        await using var host = await Start(
            new NodeDeclaration("data:store", "data") { Route = "test://store", Owner = store, Profile = new AdapterProfile { Timeout = TimeSpan.FromSeconds(5) } },
            new NodeDeclaration("data:cache", "data")
            {
                Required = true,
                Dependencies = [NodeDependency.On("data:store")],
                Profile = new AdapterProfile { Timeout = TimeSpan.FromSeconds(5) }
            });
        var graph = host.Services.GetRequiredService<AdapterGraph>();
        var storeNode = graph.Node("data:store");
        var cacheNode = graph.Node("data:cache");
        await Until(() => cacheNode.Status.State == NodeState.Ready);

        store.Reachable = false;
        storeNode.Status.State.Should().Be(NodeState.Ready, "nothing has looked at the store since it went away");

        await cacheNode.Recheck();

        storeNode.Status.State.Should().Be(NodeState.Unavailable);
        storeNode.Status.Reason.Should().Be(AdapterReason.Unreachable);
        cacheNode.Status.State.Should().Be(NodeState.Unavailable);
        cacheNode.Status.Reason.Should().Be(AdapterReason.MissingDependency);
    }

    [Fact]
    public async Task Callers_that_arrive_while_a_run_is_in_flight_share_it()
    {
        var step = new HeldStep();
        await using var host = await Start(new NodeDeclaration("ai:held", "ai")
        {
            Required = true,
            Steps = [step],
            Profile = new AdapterProfile { Timeout = TimeSpan.FromSeconds(10) }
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
            Profile = new AdapterProfile { Timeout = TimeSpan.FromSeconds(10) }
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
    public async Task A_fine_step_with_a_message_leaves_the_node_ready_with_the_message_and_a_limit_outranks_it()
    {
        await using var host = await Start(
            new NodeDeclaration("storage:noted", "storage") { Steps = [new NotingStep("spec.note.a", "Rebuilding a."), new NotingStep("spec.note.b", "Rebuilding b.")] },
            new NodeDeclaration("storage:limited", "storage") { Steps = [new NotingStep("spec.note.a", "Rebuilding a."), new DegradingStep()] });
        var graph = host.Services.GetRequiredService<AdapterGraph>();
        var noted = graph.Node("storage:noted");
        var limited = graph.Node("storage:limited");

        await Until(() => noted.Status.State == NodeState.Ready && limited.Status.State == NodeState.Degraded);

        noted.Status.Reason.Should().BeNull();
        noted.Status.Correction.Should().BeNull();
        noted.Status.Message.Should().Be("Rebuilding a.; Rebuilding b.");
        limited.Status.Message.Should().Be("No index; scans instead.");
        var facts = KoanStartupFactView.Compile(host.Services.GetRequiredService<IKoanRuntimeFacts>().Current).Nodes;
        facts.Single(f => f.Subject == "storage:noted").State.Should().Be(KoanFactState.Healthy);
        FluentActions.Invoking(() => StepVerdict.FineWith(" ")).Should().Throw<ArgumentException>();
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

    [Fact]
    public async Task A_capability_dependency_is_answered_by_the_binding_of_the_node_that_has_it()
    {
        var store = new ConditionalStore();
        await using var host = await Start(
            new NodeDeclaration("data:rows", "data") { Owner = store },
            new NodeDeclaration("auth:atproto", "auth")
            {
                Required = true,
                Dependencies = [NodeDependency.OnCapability<IConditionalWrite>()]
            });
        var graph = host.Services.GetRequiredService<AdapterGraph>();
        var rows = graph.Node("data:rows");

        rows.Capabilities.Get<IConditionalWrite>().Should().BeSameAs(store);
        rows.Required.Should().BeTrue("the required node needs the capability it provides");
        await graph.Node("auth:atproto").Ready();
    }

    [Fact]
    public async Task A_capability_dependency_nothing_has_keeps_the_node_from_serving()
    {
        await using var host = await Start(
            new NodeDeclaration("data:plain", "data") { Owner = new object() },
            new NodeDeclaration("auth:atproto", "auth")
            {
                Required = true,
                Dependencies = [NodeDependency.OnCapability<IConditionalWrite>()]
            });
        var node = host.Services.GetRequiredService<AdapterGraph>().Node("auth:atproto");

        await Until(() => node.Status.State == NodeState.Unavailable);
        node.Status.Reason.Should().Be(AdapterReason.MissingDependency);
    }

    [Fact]
    public async Task A_profile_with_no_finite_timeout_is_misconfigured_until_changed()
    {
        var step = new HeldStep();
        step.Release.TrySetResult();
        await using var host = await Start(new NodeDeclaration("ai:unbounded", "ai")
        {
            Steps = [step],
            Profile = new AdapterProfile { Timeout = Timeout.InfiniteTimeSpan }
        });
        var node = host.Services.GetRequiredService<AdapterGraph>().Node("ai:unbounded");

        node.Status.State.Should().Be(NodeState.Unavailable);
        node.Status.Reason.Should().Be(AdapterReason.Misconfigured);
        node.Status.Correction.Should().Contain("Timeout");
        await FluentActions.Awaiting(() => node.Ready().AsTask()).Should().ThrowAsync<NodeNotReadyException>();
        step.Runs.Should().Be(0, "compose refused the node before any step");
    }

    [Fact]
    public async Task A_profile_with_a_longest_name_of_no_bytes_is_misconfigured_until_changed()
    {
        var step = new HeldStep();
        step.Release.TrySetResult();
        await using var host = await Start(new NodeDeclaration("data:nameless", "data")
        {
            Steps = [step],
            Profile = new AdapterProfile { Names = new NameGrammar { MaxBytes = 0 } }
        });
        var node = host.Services.GetRequiredService<AdapterGraph>().Node("data:nameless");

        node.Status.State.Should().Be(NodeState.Unavailable);
        node.Status.Reason.Should().Be(AdapterReason.Misconfigured);
        node.Status.Correction.Should().Contain("Names.MaxBytes");
        step.Runs.Should().Be(0, "compose refused the node before any step");
    }

    [Fact]
    public async Task A_node_that_could_not_reach_its_route_is_retried_in_the_background_on_the_host_clock()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var store = new SwitchProbe(reachable: false);
        await using var host = await Start(time,
            new NodeDeclaration("data:late", "data") { Route = "test://late", Owner = store });
        var node = host.Services.GetRequiredService<AdapterGraph>().Node("data:late");
        await Until(() => node.Status.State == NodeState.Unavailable);

        store.Reachable = true;
        node.Status.State.Should().Be(NodeState.Unavailable, "nothing reruns it before its retry is due");
        time.Advance(TimeSpan.FromSeconds(2));

        await Until(() => node.Status.State == NodeState.Ready);
    }

    [Fact]
    public async Task A_parent_shows_its_failing_children_read_from_their_own_states_until_they_leave()
    {
        await using var host = await Start(new NodeDeclaration("data:parent", "data") { ChildCapacity = 2 });
        var graph = host.Services.GetRequiredService<AdapterGraph>();
        var parent = graph.Node("data:parent");
        await Until(() => parent.Status.State == NodeState.Ready);

        var down = new SwitchProbe(reachable: false);
        var failing = parent.Child("a", id => new NodeDeclaration(id, "data") { Route = "test://a", Owner = down });
        await failing.Recheck();

        failing.Status.State.Should().Be(NodeState.Unavailable);
        parent.Status.State.Should().Be(NodeState.Degraded, "an unavailable child shows on its ready parent");
        parent.Status.Message.Should().Contain("'data:parent/a'");
        parent.Status.Serves.Should().BeTrue("children never stop their parent from serving");
        await parent.Ready();
        NodeFact(host, "data:parent").State.Should().Be(KoanFactState.Degraded);
        NodeSample(host, "data:parent").Facts!["state"].Should().Be("degraded");

        down.Reachable = true;
        await failing.Recheck();
        parent.Status.State.Should().Be(NodeState.Ready, "the child recovered, and the parent reads it");

        down.Reachable = false;
        await failing.Recheck();
        parent.Status.State.Should().Be(NodeState.Degraded);
        parent.Forget("a").Should().BeTrue();
        parent.Status.State.Should().Be(NodeState.Ready, "a forgotten child no longer shows");
        NodeFact(host, "data:parent").State.Should().Be(KoanFactState.Healthy);

        var again = parent.Child("a", id => new NodeDeclaration(id, "data") { Route = "test://a", Owner = down });
        await again.Recheck();
        parent.Status.State.Should().Be(NodeState.Degraded);
        foreach (var key in new[] { "b", "c" })
        {
            var healthy = parent.Child(key, id => new NodeDeclaration(id, "data") { Route = $"test://{key}", Owner = new SwitchProbe(true) });
            await healthy.Recheck();
        }

        parent.Status.State.Should().Be(NodeState.Ready, "the failing child was evicted past the child capacity");
    }

    [Fact]
    public async Task A_node_turned_off_is_inactive_when_nobody_requires_it_and_unavailable_when_one_does()
    {
        await using var host = await Start(
            new NodeDeclaration("ai:optional", "ai") { Steps = [new DisabledStep()] },
            new NodeDeclaration("ai:required", "ai") { Required = true, Steps = [new DisabledStep()] });
        var graph = host.Services.GetRequiredService<AdapterGraph>();
        var optional = graph.Node("ai:optional");
        var required = graph.Node("ai:required");
        await Until(() => optional.Status.State != NodeState.Pending && required.Status.State != NodeState.Pending);

        optional.Status.State.Should().Be(NodeState.Inactive, "turned off and required by nobody, it is not in use");
        optional.Status.Reason.Should().Be(AdapterReason.Disabled);
        required.Status.State.Should().Be(NodeState.Unavailable, "a required node turned off is a failure");
        required.Status.Reason.Should().Be(AdapterReason.Disabled);
        graph.IsReady.Should().BeFalse();
    }

    [Fact]
    public async Task A_dependent_shows_its_dependency_going_away_and_coming_back_without_running_again()
    {
        var store = new SwitchProbe(reachable: true);
        var step = new HeldStep();
        step.Release.TrySetResult();
        await using var host = await Start(
            new NodeDeclaration("data:store", "data") { Route = "test://store", Owner = store, Profile = new AdapterProfile { Timeout = TimeSpan.FromSeconds(5) } },
            new NodeDeclaration("data:cache", "data")
            {
                Required = true,
                Dependencies = [NodeDependency.On("data:store")],
                Steps = [step],
                Profile = new AdapterProfile { Timeout = TimeSpan.FromSeconds(5) }
            });
        var graph = host.Services.GetRequiredService<AdapterGraph>();
        var storeNode = graph.Node("data:store");
        var cacheNode = graph.Node("data:cache");
        await Until(() => cacheNode.Status.State == NodeState.Ready);
        var runs = step.Runs;

        store.Reachable = false;
        await storeNode.Recheck();

        cacheNode.Status.State.Should().Be(NodeState.Unavailable, "the cache stands on a store that cannot serve");
        cacheNode.Status.Reason.Should().Be(AdapterReason.MissingDependency);
        cacheNode.Status.Message.Should().Contain("'data:store'");
        graph.IsReady.Should().BeFalse();
        NodeSample(host, "data:cache").Status.Should().Be(HealthStatus.Unhealthy);
        NodeFact(host, "data:cache").State.Should().Be(KoanFactState.Rejected);
        await FluentActions.Awaiting(() => cacheNode.Ready().AsTask())
            .Should().ThrowAsync<NodeNotReadyException>("first use awaits the store, which still cannot serve");

        store.Reachable = true;
        await cacheNode.Ready();

        cacheNode.Status.State.Should().Be(NodeState.Ready);
        graph.IsReady.Should().BeTrue();
        step.Runs.Should().Be(runs, "the cache's own state never changed; only what it stands on did");
    }

    [Fact]
    public async Task Facts_are_read_when_asked_and_their_sequence_moves_with_each_write()
    {
        var store = new SwitchProbe(reachable: true);
        await using var host = await Start(
            new NodeDeclaration("data:store", "data") { Route = "test://store", Owner = store, Profile = new AdapterProfile { Timeout = TimeSpan.FromSeconds(5) } });
        var facts = host.Services.GetRequiredService<IKoanRuntimeFacts>();
        var storeNode = host.Services.GetRequiredService<AdapterGraph>().Node("data:store");
        await Until(() => storeNode.Status.State == NodeState.Ready);

        var before = facts.Current;
        facts.Current.Should().BeSameAs(before, "nothing changed, so the envelope is not built again");
        NodeFact(host, "data:store").State.Should().Be(KoanFactState.Healthy);

        store.Reachable = false;
        await storeNode.Recheck();

        facts.Current.Sequence.Should().BeGreaterThan(before.Sequence);
        NodeFact(host, "data:store").State.Should().Be(KoanFactState.Rejected);
        NodeFact(host, "data:store").ReasonCode.Should().Be(nameof(AdapterReason.Unreachable));
    }

    private static readonly string[] ThreeRoutes = ["test://one", "test://two", "test://three"];

    private static NodeDeclaration Routed(RoutedProbe probe) => new("ai:pool", "ai")
    {
        Routes = ThreeRoutes,
        Owner = probe,
        Profile = new AdapterProfile { Timeout = TimeSpan.FromSeconds(5) }
    };

    [Fact]
    public async Task A_node_with_several_routes_serves_while_any_serves_and_names_the_first_route_down()
    {
        var probe = new RoutedProbe("test://one");
        await using var host = await Start(Routed(probe));
        var node = host.Services.GetRequiredService<AdapterGraph>().Node("ai:pool");
        await Until(() => node.Status.State != NodeState.Pending);

        node.Route.Should().Be("test://one", "the first route is the node's own");
        node.Status.State.Should().Be(NodeState.Degraded);
        node.Status.Serves.Should().BeTrue();
        node.Status.Message.Should().Contain("'ai:pool/test://one'");
        await node.Ready();
        var children = ThreeRoutes.Select(node.RouteChild).ToArray();
        children[0].Status.State.Should().Be(NodeState.Unavailable);
        children[1].Status.State.Should().Be(NodeState.Ready);
        children[2].Status.State.Should().Be(NodeState.Ready);
        children[1].Route.Should().Be("test://two");
        probe.Probed.Should().Equal(ThreeRoutes);
    }

    [Fact]
    public async Task Route_child_returns_the_child_reach_created_and_refuses_an_undeclared_route()
    {
        var probe = new RoutedProbe("test://one");
        await using var host = await Start(Routed(probe), new NodeDeclaration("ai:solo", "ai") { Routes = ["test://solo"] });
        var graph = host.Services.GetRequiredService<AdapterGraph>();
        var node = graph.Node("ai:pool");
        await Until(() => node.Status.State == NodeState.Degraded);

        var first = node.RouteChild("test://one");
        first.Status.State.Should().Be(NodeState.Unavailable, "it is the child reach wrote");
        first.Id.Should().Be("ai:pool/test://one");
        node.RouteChild("test://one").Should().BeSameAs(first);
        node.Child("test://one", _ => throw new InvalidOperationException("never declared")).Should().BeSameAs(first);
        FluentActions.Invoking(() => node.RouteChild("test://four")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => graph.Node("ai:solo").RouteChild("test://solo")).Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task Route_children_are_never_evicted_by_the_child_capacity()
    {
        var probe = new RoutedProbe("test://one");
        await using var host = await Start(Routed(probe) with { ChildCapacity = 1 });
        var node = host.Services.GetRequiredService<AdapterGraph>().Node("ai:pool");
        await Until(() => node.Status.State == NodeState.Degraded);
        var children = ThreeRoutes.Select(node.RouteChild).ToArray();

        foreach (var key in new[] { "a", "b", "c" })
            node.Child(key, id => new NodeDeclaration(id, "ai"));

        ThreeRoutes.Select(node.RouteChild).Should().Equal(children, "each route keeps its one child");
        children[1].Status.State.Should().Be(NodeState.Ready);
        node.Status.Message.Should().Contain("'ai:pool/test://one'", "the route child still shows on its parent");
        probe.Probed.Should().HaveCount(3, "no route child was created again and reached a second time");
    }

    [Fact]
    public async Task During_its_parents_run_a_route_child_shows_its_own_state_and_serves()
    {
        var probe = new RoutedProbe("test://one");
        var step = new HeldStep();
        await using var host = await Start(Routed(probe) with { Steps = [step] });
        var node = host.Services.GetRequiredService<AdapterGraph>().Node("ai:pool");
        await step.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        node.Status.State.Should().Be(NodeState.Pending, "the parent is still at its Validate step");
        var first = node.RouteChild("test://one");
        var second = node.RouteChild("test://two");
        first.Status.State.Should().Be(NodeState.Unavailable);
        first.Status.Reason.Should().Be(AdapterReason.Unreachable, "the reason is its own reach, not its parent");
        second.Status.Serves.Should().BeTrue("a route child is how its parent reaches, not a node that stands on it");
        await second.Ready().AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        step.Release.TrySetResult();
        await Until(() => node.Status.State == NodeState.Degraded);
    }

    [Fact]
    public async Task A_parent_refused_after_a_recheck_refuses_its_caller_while_a_route_child_answers_its_own_reach_and_a_keyed_child_stands_on_it()
    {
        var probe = new RoutedProbe("test://one");
        var step = new ThrowingStep { Fails = false };
        await using var host = await Start(Routed(probe) with { Steps = [step] });
        var node = host.Services.GetRequiredService<AdapterGraph>().Node("ai:pool");
        await Until(() => node.Status.State == NodeState.Degraded);
        var keyed = node.Child("k", id => new NodeDeclaration(id, "ai") { Route = "test://k", Owner = new SwitchProbe(true) });
        await keyed.Recheck();
        keyed.Status.State.Should().Be(NodeState.Ready);

        step.Fails = true;
        await node.Recheck();

        node.Status.State.Should().Be(NodeState.Unavailable);
        await FluentActions.Awaiting(() => node.Ready().AsTask())
            .Should().ThrowAsync<FormatException>("a caller goes through the parent, which refuses");
        keyed.Status.State.Should().Be(NodeState.Unavailable, "a keyed child stands on its parent");
        keyed.Status.Reason.Should().Be(AdapterReason.MissingDependency);
        var second = node.RouteChild("test://two");
        second.Status.State.Should().Be(NodeState.Ready, "a route child's shown state is its own");
        await second.Ready().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_node_with_every_route_down_is_unavailable_with_the_first_route_reason()
    {
        var probe = new RoutedProbe(ThreeRoutes);
        await using var host = await Start(Routed(probe));
        var node = host.Services.GetRequiredService<AdapterGraph>().Node("ai:pool");
        await Until(() => node.Status.State != NodeState.Pending);

        node.Status.State.Should().Be(NodeState.Unavailable);
        node.Status.Reason.Should().Be(AdapterReason.Unreachable);
        node.Status.Message.Should().Contain("test://one");
    }

    [Fact]
    public async Task A_recheck_reaches_every_route_again()
    {
        var probe = new RoutedProbe("test://one");
        await using var host = await Start(Routed(probe));
        var node = host.Services.GetRequiredService<AdapterGraph>().Node("ai:pool");
        await Until(() => node.Status.State == NodeState.Degraded);

        probe.Down.Clear();
        await node.Recheck();

        node.Status.State.Should().Be(NodeState.Ready);
        node.Status.Message.Should().NotContain("test://one");
    }

    [Fact]
    public async Task A_node_declaring_both_route_and_routes_is_misconfigured_without_a_throw()
    {
        var probe = new RoutedProbe();
        await using var host = await Start(Routed(probe) with { Route = "test://solo" });
        var node = host.Services.GetRequiredService<AdapterGraph>().Node("ai:pool");
        await Until(() => node.Status.State != NodeState.Pending);

        node.Status.State.Should().Be(NodeState.Unavailable);
        node.Status.Reason.Should().Be(AdapterReason.Misconfigured);
        node.Status.Message.Should().Contain("Route").And.Contain("Routes");
        probe.Probed.Should().BeEmpty("compose refused the node before reach");
    }

    [Fact]
    public async Task A_single_route_list_behaves_as_a_route()
    {
        var probe = new RoutedProbe();
        await using var host = await Start(Routed(probe) with { Routes = ["test://only"] });
        var node = host.Services.GetRequiredService<AdapterGraph>().Node("ai:pool");
        await Until(() => node.Status.State == NodeState.Ready);

        node.Route.Should().Be("test://only");
        probe.Probed.Should().Equal("test://only");
        var child = node.Child("test://only", id => new NodeDeclaration(id, "ai"));
        child.Status.State.Should().Be(NodeState.Pending, "no child was reached: the node probed its own route");
    }

    private static HealthSample NodeSample(RunningHost host, string id)
        => host.Services.GetRequiredService<IHealthAggregator>().GetSnapshot().Components
            .Single(c => c.Component == AdapterGraph.HealthComponentPrefix + id);

    private static KoanFact NodeFact(RunningHost host, string id)
        => host.Services.GetRequiredService<IKoanRuntimeFacts>().Current.Facts
            .Single(f => f.Code == Constants.Diagnostics.Codes.NodeStatus && f.Subject == id);

    private static Task<RunningHost> Start(params NodeDeclaration[] declarations) => Start(null, declarations);

    private static async Task<RunningHost> Start(TimeProvider? time, params NodeDeclaration[] declarations)
    {
        var builder = Host.CreateApplicationBuilder();
        if (time is not null) builder.Services.AddSingleton(time);
        builder.Configuration[Koan.Core.Hosting.Workers.KoanWorkersOptions.EnabledKey] = "false";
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

    private sealed class RoutedProbe(params string[] down) : IAdapterProbe
    {
        public HashSet<string> Down { get; } = [.. down];
        public System.Collections.Concurrent.ConcurrentQueue<string> Probed { get; } = new();

        public ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
        {
            Probed.Enqueue(route);
            return ValueTask.FromResult(Down.Contains(route)
                ? ProbeResult.Failed(AdapterReason.Unreachable, $"Nothing answers at {route}.", "Start the server.")
                : ProbeResult.Reached("answered"));
        }
    }

    private interface IConditionalWrite
    {
        bool WriteIf(string key, string expected);
    }

    private sealed class ConditionalStore : IConditionalWrite
    {
        public bool WriteIf(string key, string expected) => true;
    }

    [Fact]
    public async Task Rebind_runs_a_started_dependent_on_the_new_target_and_recomputes_requiredness()
    {
        using var graph = new AdapterGraph(TimeProvider.System);
        var first = graph.Declare(new NodeDeclaration("first", "data"));
        var leaf = graph.Declare(new NodeDeclaration("leaf", "data"));
        var second = graph.Declare(new NodeDeclaration("second", "data")
        {
            Dependencies = [NodeDependency.On(leaf.Id)]
        });
        var step = new RebindStep();
        var dependent = graph.Declare(new NodeDeclaration("dependent", "data")
        {
            Required = true,
            Dependencies = [NodeDependency.On(first.Id)],
            Steps = [step]
        });

        await graph.Start();
        first.Required.Should().BeTrue();
        second.Required.Should().BeFalse();
        leaf.Required.Should().BeFalse();

        graph.Rebind(dependent, NodeDependency.On(second.Id));
        (await step.Rebound.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken))
            .Should().Be(second.Id);
        dependent.Declaration.Dependencies.Should().Equal(NodeDependency.On(second.Id));
        first.Required.Should().BeFalse();
        second.Required.Should().BeTrue();
        leaf.Required.Should().BeTrue();
    }

    [Fact]
    public void Rebind_refuses_an_undeclared_target_or_cycle_with_the_path_and_keeps_the_previous_edge()
    {
        using var graph = new AdapterGraph(TimeProvider.System);
        var original = graph.Declare(new NodeDeclaration("original", "data"));
        var dependent = graph.Declare(new NodeDeclaration("dependent", "data")
        {
            Dependencies = [NodeDependency.On(original.Id)]
        });
        var descendant = graph.Declare(new NodeDeclaration("descendant", "data")
        {
            Dependencies = [NodeDependency.On(dependent.Id)]
        });

        var missing = () => graph.Rebind(dependent, NodeDependency.On("missing"));
        missing.Should().Throw<InvalidOperationException>().WithMessage("*dependent -> missing*");
        var cycle = () => graph.Rebind(dependent, NodeDependency.On(descendant.Id));
        cycle.Should().Throw<InvalidOperationException>().WithMessage("*dependent -> descendant -> dependent*");
        dependent.Declaration.Dependencies.Should().Equal(NodeDependency.On(original.Id));
    }

    [Fact]
    public void Declare_and_rebind_refuse_capability_mediated_cycles()
    {
        using var graph = new AdapterGraph(TimeProvider.System);
        var provider = graph.Declare(new NodeDeclaration("cap-provider", "data")
        {
            Owner = new ConditionalStore()
        });
        var consumer = graph.Declare(new NodeDeclaration("cap-consumer", "data")
        {
            Dependencies = [NodeDependency.OnCapability<IConditionalWrite>()]
        });

        var selfCap = () => graph.Rebind(provider, NodeDependency.OnCapability<IConditionalWrite>());
        selfCap.Should().Throw<InvalidOperationException>().WithMessage("*cap-provider*");

        var twoNodeCap = () => graph.Rebind(provider, NodeDependency.On(consumer.Id));
        twoNodeCap.Should().Throw<InvalidOperationException>().WithMessage("*cap-provider -> cap-consumer -> cap-provider*");

        var lateProvider = () => graph.Declare(new NodeDeclaration("late-provider", "data")
        {
            Owner = new ConditionalStore(),
            Dependencies = [NodeDependency.On(consumer.Id)]
        });
        lateProvider.Should().Throw<InvalidOperationException>().WithMessage("*late-provider*");
    }

    [Fact]
    public async Task Rebind_marks_started_node_pending_until_rebound_and_reconciles_inactive_required_state()
    {
        using var graph = new AdapterGraph(TimeProvider.System);
        var first = graph.Declare(new NodeDeclaration("first", "data"));
        var second = graph.Declare(new NodeDeclaration("second", "data")
        {
            Steps = [new DisabledStep()]
        });
        var gateStep = new HeldStep();
        var dependent = graph.Declare(new NodeDeclaration("dependent", "data")
        {
            Required = true,
            Dependencies = [NodeDependency.On(first.Id)],
            Steps = [gateStep]
        });

        var startTask = graph.Start();
        await gateStep.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        gateStep.Release.SetResult();
        await startTask;

        dependent.Status.State.Should().Be(NodeState.Ready);
        second.Status.State.Should().Be(NodeState.Inactive);
        second.Required.Should().BeFalse();

        graph.Rebind(dependent, NodeDependency.On(second.Id));
        dependent.Own.State.Should().Be(NodeState.Pending, "rebind clears readiness until the new edge initializes");
        dependent.Status.State.Should().Be(NodeState.Pending);
        second.Required.Should().BeTrue();
        second.Own.State.Should().Be(NodeState.Unavailable, "becoming required promotes Inactive NotConfigured/Disabled to Unavailable");
        await Until(() => dependent.Status.State == NodeState.Unavailable);
        dependent.Status.State.Should().Be(NodeState.Unavailable);
    }

    private sealed class RebindStep : IInitializationStep
    {
        private int _runs;
        public TaskCompletionSource<string> Rebound { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public InitializationTier Tier => InitializationTier.Validate;
        public int Order => 0;
        public string Id => "spec.rebind";

        public ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct)
        {
            if (Interlocked.Increment(ref _runs) == 2)
                Rebound.SetResult(node.Declaration.Dependencies.Single().NodeId!);
            return ValueTask.FromResult(StepVerdict.Fine);
        }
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

    private sealed class DisabledStep : IInitializationStep
    {
        public InitializationTier Tier => InitializationTier.Validate;
        public int Order => 0;
        public string Id => "spec.disabled";

        public ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct)
            => ValueTask.FromResult(StepVerdict.CouldNot(AdapterReason.Disabled, "The configuration turned it off.",
                "Set its Enabled to true.", untilChanged: true));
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

    private sealed class NotingStep(string id, string note) : IInitializationStep
    {
        public InitializationTier Tier => InitializationTier.Verify;
        public int Order => 0;
        public string Id => id;

        public ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct) => ValueTask.FromResult(StepVerdict.FineWith(note));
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
