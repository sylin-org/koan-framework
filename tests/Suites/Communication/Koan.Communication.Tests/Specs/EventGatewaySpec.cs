using AwesomeAssertions;
using Koan.Communication.AdapterSurface.Support;
using Koan.Communication.Tests.Support;
using Koan.Core;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Testing.Integration;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Tests.Communication.Specs;

/// <summary>Rollout item 4: the type-scoped Events gateway — Note.Events.On&lt;T&gt;(handler) —
/// lambda handlers enter the same binding pipeline as discovered IHandleEntityEvent classes. A registration belongs to
/// the host that composed it.</summary>
public sealed class EventGatewaySpec
{
    public sealed class Note : Entity, Koan.Data.Abstractions.IAmbientExempt
    {
        public string Title { get; set; } = "";
    }

    public sealed record NoteCreated(string Title);

    private static Task<IntegrationHost> StartHost(Action? declare = null) =>
        CommunicationTestHost.Start(new object(), TestContext.Current.CancellationToken, declare: declare);

    [Fact]
    public async Task a_handler_declared_while_the_host_composes_receives_the_raise()
    {
        var ct = TestContext.Current.CancellationToken;
        var received = new List<string>();
        await using var host = await StartHost(() => Note.EventGateway.On<NoteCreated>((note, occurrence, _) =>
        {
            lock (received) received.Add($"{note.Title}:{occurrence.Details?.Title}");
            return Task.CompletedTask;
        }));

        var note = await new Note { Title = "gateway probe" }.Save(ct);
        var settled = await (await note.Events.Raise(new NoteCreated("created"), ct)).WaitForSettlement(ct);

        settled.Delivered.Should().Be(1);
        lock (received) received.Should().Equal("gateway probe:created");
    }

    [Fact]
    public async Task zero_subscribers_is_accepted_on_the_events_lane()
    {
        await using var host = await StartHost();

        var note = new Note { Title = "no subscribers" };
        await note.Save();
        var acceptance = await note.Events.Raise<NoteCreated>();

        acceptance.Should().NotBeNull("zero-subscriber acceptance is legal on the Events lane");
    }

    [Fact]
    public void a_registration_outside_a_composition_throws_and_names_itself()
    {
        var register = () => Note.EventGateway.On<NoteCreated>((_, _, _) => Task.CompletedTask);

        register.Should().Throw<InvalidOperationException>()
            .WithMessage("*Note.EventGateway.On*AddKoan*");
    }

    [Fact]
    public async Task a_registration_made_in_one_host_is_not_seen_and_does_not_run_in_another()
    {
        var ct = TestContext.Current.CancellationToken;
        var inA = 0;
        var inB = 0;
        await using var hostA = await StartHost(() => Note.EventGateway.On<NoteCreated>((_, _, _) =>
        {
            Interlocked.Increment(ref inA);
            return Task.CompletedTask;
        }));
        await using var hostB = await StartHost(() => Note.EventGateway.On<NoteCreated>((_, _, _) =>
        {
            Interlocked.Increment(ref inB);
            return Task.CompletedTask;
        }));
        await using var hostC = await StartHost();

        using (hostA.Enter())
        {
            var note = await new Note { Title = "a" }.Save(ct);
            (await (await note.Events.Raise(new NoteCreated("a"), ct)).WaitForSettlement(ct)).Delivered.Should().Be(1);
        }

        Volatile.Read(ref inA).Should().Be(1);
        Volatile.Read(ref inB).Should().Be(0, "host A's raise never reaches host B's handler");

        using (hostC.Enter())
        {
            var note = await new Note { Title = "c" }.Save(ct);
            (await (await note.Events.Raise(new NoteCreated("c"), ct)).WaitForSettlement(ct)).Delivered
                .Should().Be(0, "a host that declared nothing has no gateway handler");
        }

        Volatile.Read(ref inA).Should().Be(1);
        Volatile.Read(ref inB).Should().Be(0);
    }
}
