using AwesomeAssertions;
using Koan.Core.Context;
using Xunit;

namespace Koan.Core.Tests.Context;

/// <summary>
/// Pins carried-context admission: a bag from an ingress below host-trusted is validated, then each present axis is
/// admitted by its carrier before anything is restored; a host-trusted bag never reaches admission; refusals are typed,
/// recreated at the host boundary, and never echo the carried value; a carrier that declares no admission admits.
/// </summary>
public sealed class KoanContextCarrierAdmissionSpec
{
    private sealed record AdmittedContext(string Value);

    private sealed class AdmittingCarrier(
        string axisKey,
        ContextIngressTrust minimumIngressTrust,
        Func<string, Exception?>? admissionFailure = null) : IKoanContextCarrier
    {
        public string AxisKey => axisKey;
        public ContextIngressTrust MinimumIngressTrust => minimumIngressTrust;
        public List<string> Admitted { get; } = [];
        public int RestoreCalls { get; private set; }

        public string? Capture() => KoanContext.Get<AdmittedContext>()?.Value;

        public async ValueTask Admit(string captured, CancellationToken ct)
        {
            await Task.Yield();
            Admitted.Add(captured);
            if (admissionFailure?.Invoke(captured) is { } failure)
                throw failure;
        }

        public IDisposable Restore(string captured)
        {
            RestoreCalls++;
            return KoanContext.Push(new AdmittedContext(captured));
        }

        public IDisposable Suppress() => KoanContext.Suppress<AdmittedContext>();
    }

    private sealed class PlainCarrier : IKoanContextCarrier
    {
        public string AxisKey => "test:plain";
        public ContextIngressTrust MinimumIngressTrust => ContextIngressTrust.Authenticated;
        public string? Capture() => null;
        public IDisposable Restore(string captured) => KoanContext.Push(new AdmittedContext(captured));
        public IDisposable Suppress() => KoanContext.Suppress<AdmittedContext>();
    }

    private static Dictionary<string, string> Bag(string axisKey, string value)
        => new(StringComparer.Ordinal) { [axisKey] = value };

    [Fact]
    public async Task Authenticated_ingress_admits_each_present_axis_before_restore()
    {
        var carrier = new AdmittingCarrier("test:admitted", ContextIngressTrust.Authenticated);
        var registry = new KoanContextCarrierRegistry([carrier]);
        var bag = Bag("test:admitted", "known");

        await registry.Admit(bag, ContextIngressTrust.Authenticated, TestContext.Current.CancellationToken);
        carrier.Admitted.Should().Equal("known");
        carrier.RestoreCalls.Should().Be(0, "admission never restores");

        using (registry.Restore(bag, ContextIngressTrust.Authenticated))
            KoanContext.Get<AdmittedContext>().Should().Be(new AdmittedContext("known"));
    }

    [Fact]
    public async Task Host_trusted_ingress_never_reaches_carrier_admission()
    {
        var carrier = new AdmittingCarrier(
            "test:admitted",
            ContextIngressTrust.Authenticated,
            _ => KoanContextCarrierException.AdmissionRefused("test:admitted"));
        var registry = new KoanContextCarrierRegistry([carrier]);

        await registry.Admit(
            Bag("test:admitted", "local"),
            ContextIngressTrust.HostTrusted,
            TestContext.Current.CancellationToken);

        carrier.Admitted.Should().BeEmpty();
    }

    [Fact]
    public async Task A_refused_value_fails_typed_without_echoing_the_value_and_nothing_is_restored()
    {
        const string secret = "v1:id:phantom-tenant";
        var poisoned = KoanContextCarrierException.AdmissionRefused("test:spoofed");
        poisoned.Data["payload"] = secret;
        poisoned.HelpLink = secret;
        var carrier = new AdmittingCarrier("test:admitted", ContextIngressTrust.Authenticated, _ => poisoned);
        var registry = new KoanContextCarrierRegistry([carrier]);

        var admit = async () => await registry.Admit(
            Bag("test:admitted", secret),
            ContextIngressTrust.Authenticated,
            TestContext.Current.CancellationToken);

        var failure = (await admit.Should().ThrowAsync<KoanContextCarrierException>()).Which;
        failure.Failure.Should().Be(KoanContextCarrierException.FailureKind.AdmissionRefused);
        failure.AxisKeys.Should().Equal("test:admitted");
        failure.Message.Should().NotContain(secret).And.NotContain("test:spoofed");
        failure.Data.Count.Should().Be(0);
        failure.HelpLink.Should().BeNull();
        failure.InnerException.Should().BeNull();
        carrier.RestoreCalls.Should().Be(0);
        KoanContext.Get<AdmittedContext>().Should().BeNull();
    }

    [Fact]
    public async Task An_unexpected_admission_failure_is_sanitized()
    {
        const string secret = "private-admission-detail";
        var carrier = new AdmittingCarrier(
            "test:admitted",
            ContextIngressTrust.Authenticated,
            captured => new InvalidOperationException($"{secret} {captured}"));
        var registry = new KoanContextCarrierRegistry([carrier]);

        var admit = async () => await registry.Admit(
            Bag("test:admitted", "value"),
            ContextIngressTrust.Authenticated,
            TestContext.Current.CancellationToken);

        var failure = (await admit.Should().ThrowAsync<KoanContextCarrierException>()).Which;
        failure.Failure.Should().Be(KoanContextCarrierException.FailureKind.RestoreFailed);
        failure.Message.Should().NotContain(secret);
        failure.InnerException.Should().BeNull();
    }

    [Fact]
    public async Task An_under_trusted_bag_fails_validation_before_any_carrier_admits()
    {
        var carrier = new AdmittingCarrier("test:admitted", ContextIngressTrust.Authenticated);
        var registry = new KoanContextCarrierRegistry([carrier]);

        var admit = async () => await registry.Admit(
            Bag("test:admitted", "value"),
            ContextIngressTrust.Unverified,
            TestContext.Current.CancellationToken);

        (await admit.Should().ThrowAsync<KoanContextCarrierException>())
            .Which.Failure.Should().Be(KoanContextCarrierException.FailureKind.InsufficientIngressTrust);
        carrier.Admitted.Should().BeEmpty();
    }

    [Fact]
    public async Task A_carrier_that_declares_no_admission_admits_every_value()
    {
        var registry = new KoanContextCarrierRegistry([new PlainCarrier()]);

        var admit = async () => await registry.Admit(
            Bag("test:plain", "anything"),
            ContextIngressTrust.Authenticated,
            TestContext.Current.CancellationToken);

        await admit.Should().NotThrowAsync();
    }
}
