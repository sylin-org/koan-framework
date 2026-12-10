using System.Net;
using Koan.Core.Failures;
using Koan.Core.Routes;
using Microsoft.Extensions.Time.Testing;

namespace Koan.Core.Tests.Routes;

/// <summary>The probe mandate of the adapter-convergence specs (section 3, core 5.4): bounded, never throws, a reason.</summary>
public sealed class ProbeResultSpec
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(200);

    [Fact]
    public async Task A_probe_that_hangs_is_unreachable_at_its_deadline()
    {
        var time = new FakeTimeProvider();

        // Within registers its deadline before it first yields, so the pending call already waits on the fake clock.
        var pending = ProbeResult.Within(new Probe((_, ct) => new ValueTask<ProbeResult>(Hang())), "route", Short, time)
            .AsTask();
        pending.IsCompleted.Should().BeFalse("the probe never answers and the deadline has not passed");

        time.Advance(Short + TimeSpan.FromMilliseconds(1));
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        result.Reason.Should().Be(AdapterReason.Unreachable);
        result.Correction.Should().NotBeNullOrWhiteSpace();

        // Ignores its token on purpose: the deadline must hold even then.
        static async Task<ProbeResult> Hang()
        {
            await Task.Delay(Timeout.Infinite);
            return ProbeResult.Reached("never");
        }
    }

    [Fact]
    public async Task A_probe_that_throws_is_classified_not_rethrown()
    {
        var result = await ProbeResult.Within(
            new Probe((_, _) => throw new AdapterFailureException(AdapterFailureKind.Unauthenticated, "401", retrySafe: false, "refused")),
            "route", Short, new FakeTimeProvider());

        result.Reason.Should().Be(AdapterReason.Unauthenticated);
    }

    [Fact]
    public async Task The_callers_own_cancellation_is_not_swallowed()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var act = async () => await ProbeResult.Within(
            new Probe((_, ct) => new ValueTask<ProbeResult>(Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => ProbeResult.Reached("x"), ct))),
            "route", TimeSpan.FromSeconds(10), new FakeTimeProvider(), cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public void An_http_refusal_of_the_credential_proves_the_server_is_there()
    {
        ProbeResult.From(new HttpRequestException("no", null, HttpStatusCode.Forbidden), "fix").Reason
            .Should().Be(AdapterReason.Unauthenticated);
        ProbeResult.From(new HttpRequestException("refused"), "fix").Reason.Should().Be(AdapterReason.Unreachable);
        ProbeResult.From(new TimeoutException(), "fix").Reason.Should().Be(AdapterReason.Unreachable);
    }

    [Theory]
    [InlineData(AdapterFailureKind.Unauthenticated, AdapterReason.Unauthenticated)]
    [InlineData(AdapterFailureKind.Forbidden, AdapterReason.Unauthenticated)]
    [InlineData(AdapterFailureKind.NotFound, AdapterReason.MissingDependency)]
    [InlineData(AdapterFailureKind.InvalidRequest, AdapterReason.Misconfigured)]
    [InlineData(AdapterFailureKind.Timeout, AdapterReason.Unreachable)]
    [InlineData(AdapterFailureKind.Unknown, AdapterReason.Unreachable)]
    public void A_failure_kind_stands_for_one_reason(AdapterFailureKind kind, AdapterReason reason)
        => AdapterReason.From(kind).Should().Be(reason);

    [Fact]
    public void A_failed_result_carries_its_reason_and_correction()
    {
        var result = ProbeResult.Failed(AdapterReason.MissingDependency, "no vector extension", "Install pgvector.");

        result.Reachable.Should().BeFalse();
        result.Correction.Should().Be("Install pgvector.");
        ProbeResult.Reached("ok").Reachable.Should().BeTrue();
    }

    private sealed class Probe(Func<string, CancellationToken, ValueTask<ProbeResult>> body) : IAdapterProbe
    {
        ValueTask<ProbeResult> IAdapterProbe.Probe(string route, CancellationToken ct) => body(route, ct);
    }
}
