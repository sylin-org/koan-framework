using Koan.Aws.Shared;

namespace Koan.Storage.Connector.S3.Discovery;

/// <summary>
/// The one decision point for adopting a locally running AWS Emulator as the S3 endpoint (STOR-0013).
/// Reading the emulator's files is mechanics; whether the result may be used is decided here.
/// </summary>
internal static class S3EmulatorAdoption
{
    /// <summary>
    /// Mutates <paramref name="options"/> to target a running emulator and returns a redacted provenance
    /// string, or returns null and leaves the options untouched. An explicit endpoint, an opt-out, a
    /// refused gate, or any explicit <c>AWS_*</c> identity or endpoint variable always wins.
    /// </summary>
    public static string? TryAdopt(
        S3StorageOptions options,
        bool gateAllows,
        string? emulatorRoot = null,
        Func<string, string?>? environment = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (!gateAllows || !options.DiscoverEmulator) return null;
        if (!string.IsNullOrWhiteSpace(options.Endpoint)) return null;

        // Keys or a trust root without an endpoint are still the operator naming an identity; replacing
        // them with an emulator's would send their intent somewhere they did not choose.
        if (!string.IsNullOrWhiteSpace(options.AccessKey)
            || !string.IsNullOrWhiteSpace(options.SecretKey)
            || !string.IsNullOrWhiteSpace(options.CaCertificatePath))
        {
            return null;
        }
        if (AwsEmulatorDiscovery.ExplicitAwsEnvironmentVariable(environment) is not null) return null;

        var emulator = AwsEmulatorDiscovery.Discover(emulatorRoot);

        // With authentication on, an emulator without its credentials file is one that is still starting
        // or was started with --auth off; adopting it half-configured would fail on the first signed call.
        if (emulator?.AccessKey is null || emulator.SecretKey is null) return null;

        options.Endpoint = emulator.EndpointUrl.GetLeftPart(UriPartial.Authority);
        options.UseSsl = emulator.EndpointUrl.Scheme == Uri.UriSchemeHttps;
        options.AccessKey = emulator.AccessKey;
        options.SecretKey = emulator.SecretKey;
        options.Region = emulator.Region;
        options.CaCertificatePath = emulator.CaCertificatePath;
        // The emulator keeps state in memory and starts empty, so a bucket can never pre-exist there.
        options.AutoCreateBuckets = true;
        return emulator.Redacted;
    }
}
