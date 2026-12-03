using Koan.Storage.Connector.S3.Infrastructure;
using Koan.Storage.TestKit;
using Koan.Testing.Containers;
using Koan.Testing.Integration;

namespace Koan.Storage.Connector.S3.AwsEmulator.Tests;

/// <summary>
/// The storage kit on S3 against the real AWS Emulator: HTTPS only, SigV4 with per-run keys, a per-run CA trusted
/// through <c>CaCertificatePath</c>. The emulator cannot show its wire, so only the behavioural assertions run.
/// </summary>
public sealed class S3EmulatorStorageConformance(AwsEmulatorFixture fixture) : StorageProviderConformance
{
    protected override string Store => S3StorageConstants.ProviderName;

    protected override void Configure(KoanIntegrationHost.Builder host)
    {
        var s3 = S3StorageConstants.Configuration.Section;
        host.WithSetting($"{s3}:{nameof(S3StorageOptions.Endpoint)}", fixture.EndpointUrl)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.AccessKey)}", fixture.AccessKey)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.SecretKey)}", fixture.SecretKey)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.Region)}", fixture.Region)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.UseSsl)}", "true")
            .WithSetting($"{s3}:{nameof(S3StorageOptions.CaCertificatePath)}", fixture.CaCertificatePath)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.BucketPrefix)}", Prefix)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.DiscoverEmulator)}", "false");
    }

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
    {
        var s3 = S3StorageConstants.Configuration.Section;
        host.WithSetting($"{s3}:{nameof(S3StorageOptions.Endpoint)}", $"http://127.0.0.1:{port}")
            .WithSetting($"{s3}:{nameof(S3StorageOptions.AccessKey)}", "kit")
            .WithSetting($"{s3}:{nameof(S3StorageOptions.SecretKey)}", credential)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.BucketPrefix)}", Prefix)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.DiscoverEmulator)}", "false");
    }
}
