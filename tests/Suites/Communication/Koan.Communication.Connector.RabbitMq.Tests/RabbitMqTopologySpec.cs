using Koan.Communication.Adapters;
using Koan.Core.Naming;

namespace Koan.Communication.Connector.RabbitMq.Tests;

public sealed class RabbitMqTopologySpec
{
    private static readonly CommunicationNames Names = new("app", new NameGrammar { MaxBytes = 255 });

    [Fact]
    public void Logical_channel_participates_in_routes_and_queue_identity()
    {
        var defaultBinding = Binding("default");
        var priorityBinding = Binding("priority");

        Names.Route(defaultBinding.Lane, defaultBinding.Channel, defaultBinding.ContractId)
            .Should().NotBe(Names.Route(priorityBinding.Lane, priorityBinding.Channel, priorityBinding.ContractId));
        Names.Queue(defaultBinding).Should().NotBe(Names.Queue(priorityBinding));
    }

    [Fact]
    public void Every_durable_group_dead_letters_to_its_own_queue()
    {
        var first = Binding("default");
        var second = first with { GroupId = "other-receiver@1" };
        var queue = Names.Queue(first);

        var arguments = RabbitMqCommunicationAdapter.GroupQueueArguments(Names.DeadLetterRoot, queue);

        Names.DeadLetter(first).Should().Be(queue + ".dead-letter").And.NotBe(Names.DeadLetter(second));
        Names.Root.Should().Be("koan.communication.app.v4");
        Names.DeadLetterRoot.Should().Be(Names.Root + ".dead-letter");
        arguments.Should().Contain("x-queue-type", "quorum")
            .And.Contain("x-delivery-limit", CommunicationRedelivery.Limit)
            .And.Contain("x-dead-letter-exchange", Names.DeadLetterRoot)
            .And.Contain("x-dead-letter-routing-key", queue)
            .And.Contain("x-dead-letter-strategy", "at-least-once")
            .And.Contain("x-overflow", "reject-publish");
    }

    [Fact]
    public void NameLimits_every_issued_name_fits_the_AMQP_grammar_and_stays_unique()
    {
        var names = new CommunicationNames(new string('m', 300), new NameGrammar { MaxBytes = 255 });
        var first = Binding("default");
        var second = first with { GroupId = "other-receiver@1" };

        string[] issued = [names.Root, names.DeadLetterRoot, names.Queue(first), names.DeadLetter(first), names.Queue(second)];

        issued.Should().AllSatisfy(static name => System.Text.Encoding.UTF8.GetByteCount(name).Should().BeLessThanOrEqualTo(255));
        issued.Should().OnlyHaveUniqueItems();
    }

    [Theory]
    [InlineData("amqp://user:p%40ss@broker:5672/vhost", "amqp://user@broker:5672/vhost", "p@ss")]
    [InlineData("amqp://broker:5672/", "amqp://broker:5672/", null)]
    [InlineData("auto", "auto", null)]
    [InlineData(null, "auto", null)]
    public void The_route_never_carries_the_password(string? connectionString, string route, string? password)
        => RabbitMqCommunicationAdapter.Split(connectionString).Should().Be((route, password));

    [Fact]
    public async Task A_publication_past_the_waiting_bound_is_refused_as_overloaded()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var window = new Publishing.PublisherConfirmWindow(1);
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var inFlight = window.Publish(() => new ValueTask(held.Task), ct);
        var waiting = window.Publish(() => ValueTask.CompletedTask, ct);
        var refused = () => window.Publish(() => ValueTask.CompletedTask, ct);

        (await refused.Should().ThrowAsync<Koan.Core.Failures.AdapterFailureException>())
            .Which.Kind.Should().Be(Koan.Core.Failures.AdapterFailureKind.Overloaded);
        held.SetResult();
        await Task.WhenAll(inFlight, waiting).WaitAsync(TimeSpan.FromSeconds(10), ct);
    }

    [Fact]
    public async Task The_publication_after_the_outstanding_confirm_limit_waits_until_a_confirm_settles()
    {
        var ct = TestContext.Current.CancellationToken;
        var limit = Infrastructure.Constants.Broker.OutstandingConfirms;
        await using var window = new Publishing.PublisherConfirmWindow(limit);
        var confirms = Enumerable.Range(0, limit + 1)
            .Select(static _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))
            .ToArray();
        var entered = new System.Collections.Concurrent.ConcurrentQueue<int>();
        var outstanding = 0;
        var mostOutstanding = 0;

        // Each publication is outstanding from the moment it is written until its confirm settles.
        async ValueTask Publish(int index)
        {
            var now = Interlocked.Increment(ref outstanding);
            InterlockedMax(ref mostOutstanding, now);
            entered.Enqueue(index);
            await confirms[index].Task;
            Interlocked.Decrement(ref outstanding);
        }

        var publications = Enumerable.Range(0, limit + 1)
            .Select(index => window.Publish(() => Publish(index), ct))
            .ToArray();
        await WaitUntil(() => entered.Count >= limit, ct);
        await Task.Delay(TimeSpan.FromMilliseconds(200), ct);

        entered.Should().HaveCount(limit, "the publication after the limit waits for a confirm");
        entered.Should().NotContain(limit);
        publications[limit].IsCompleted.Should().BeFalse();

        confirms[0].SetResult();
        await WaitUntil(() => entered.Contains(limit), ct);
        foreach (var confirm in confirms) confirm.TrySetResult();
        await Task.WhenAll(publications).WaitAsync(TimeSpan.FromSeconds(10), ct);

        mostOutstanding.Should().Be(limit);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        var current = Volatile.Read(ref target);
        while (value > current)
        {
            var seen = Interlocked.CompareExchange(ref target, value, current);
            if (seen == current) return;
            current = seen;
        }
    }

    private static async Task WaitUntil(Func<bool> condition, CancellationToken ct)
    {
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bound.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition())
            await Task.Delay(TimeSpan.FromMilliseconds(10), bound.Token);
    }

    private static BoundQueue Binding(string channel)
        => new(
            "mesh",
            $"transport|{channel}|order|receiver",
            CommunicationLane.Transport,
            channel,
            "order@1",
            "receiver@1");
}
