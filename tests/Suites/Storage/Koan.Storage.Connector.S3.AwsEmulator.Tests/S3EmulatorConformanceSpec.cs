using Koan.Storage.Connector.S3.Tests.Conformance;
using Koan.Testing.Containers;

namespace Koan.Storage.Connector.S3.AwsEmulator.Tests;

/// <summary>
/// The shared S3 conformance contract against the real AWS Emulator: HTTPS only, SigV4 with per-run keys, a per-run
/// CA trusted through <c>CaCertificatePath</c>, path-style addressing on <c>127.0.0.1</c>, and no pre-existing
/// buckets. The emulator cannot show its wire, so the oracle's journal hooks stay empty here and only the
/// behavioral assertions run. Roughly two thirds of the emulator's own S3 tests pass upstream: a red spec here is
/// either a provider defect or an emulator gap, and must be reported as whichever it is, never skipped.
/// </summary>
public sealed class S3EmulatorConformanceSpec(AwsEmulatorFixture fixture) : S3ProviderConformanceSpecs
{
    private static readonly TimeSpan ClockMargin = TimeSpan.FromSeconds(2);

    protected override S3StorageOptions BackendOptions() => new()
    {
        Endpoint = fixture.EndpointUrl,
        AccessKey = fixture.AccessKey,
        SecretKey = fixture.SecretKey,
        Region = fixture.Region,
        UseSsl = true,
        CaCertificatePath = fixture.CaCertificatePath,
    };

    protected override HttpClient CreateBareHttpClient() => new(PrivateRootTrust.CreateHandler(fixture.CaCertificatePath));

    // The emulator's clock cannot be moved, so a one-second URL is simply allowed to age.
    protected override Task MoveClockPast(TimeSpan expiry) => Task.Delay(expiry + ClockMargin);
}
