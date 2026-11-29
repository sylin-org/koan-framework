using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Storage.Abstractions;
using Koan.Storage.Connector.S3.Infrastructure;
using Koan.Storage.Connector.S3.Tests.Oracle;
using Koan.Storage.Infrastructure;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Storage.Connector.S3.Tests.HostSpecs;

/// <summary>
/// One real <c>AddKoan()</c> boot (ARCH-0079) whose storage profile elects the S3 provider by name and points it at
/// a fresh wire oracle; records live in the in-memory adapter and <c>Koan.Tenancy</c> is referenced, so the host is
/// tenant-segmented and Closed (Test environment). A single boot is deliberate: the framework caches per-process
/// state against the booted provider. <see cref="AppHost.Current"/> is saved and restored around it.
/// </summary>
public sealed class S3HostFixture : IAsyncLifetime
{
    public const string Profile = "s3";
    public const string Container = "blobs";

    private IServiceProvider? _previousHost;

    public string BucketPrefix { get; } = "host" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>The physical bucket the profile's container maps to.</summary>
    public string Bucket => $"{BucketPrefix}-{Container}";

    public S3WireOracle Wire { get; private set; } = null!;

    public IntegrationHost Host { get; private set; } = null!;

    public IStorageService Storage => Host.Services.GetRequiredService<IStorageService>();

    public async ValueTask InitializeAsync()
    {
        // Two keys per page, so a tenant listing of more than two objects has to follow continuation tokens.
        Wire = await S3WireOracle.Start(new S3WireOracleOptions { MaxKeysPerPage = 2 });

        var storage = StorageConstants.Constants.Configuration.Section;
        var profiles = $"{storage}:{StorageConstants.Constants.Configuration.Keys.Profiles}";
        var s3 = S3StorageConstants.Configuration.Section;
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Environment"] = "Test",
            ["Koan:Data:Sources:Default:Adapter"] = "inmemory",
            [$"{storage}:{StorageConstants.Constants.Configuration.Keys.DefaultProfile}"] = Profile,
            [$"{profiles}:{Profile}:Provider"] = S3StorageConstants.ProviderName,
            [$"{profiles}:{Profile}:Container"] = Container,
            [$"{s3}:{nameof(S3StorageOptions.Endpoint)}"] = Wire.EndpointUrl,
            [$"{s3}:{nameof(S3StorageOptions.AccessKey)}"] = Wire.AccessKey,
            [$"{s3}:{nameof(S3StorageOptions.SecretKey)}"] = Wire.SecretKey,
            [$"{s3}:{nameof(S3StorageOptions.Region)}"] = Wire.Region,
            [$"{s3}:{nameof(S3StorageOptions.BucketPrefix)}"] = BucketPrefix,
            [$"{s3}:{nameof(S3StorageOptions.AutoCreateBuckets)}"] = "true",
            // Discovery stays ON (the default) so the real post-configure runs in this Test host and must let the
            // explicit Endpoint and keys above win (S3HostOptionsSpec).
            [$"{s3}:{nameof(S3StorageOptions.DiscoverEmulator)}"] = "true",
        };

        Host = await KoanIntegrationHost.Configure()
            .WithSettings(settings)
            .ConfigureServices(services => services.AddKoan())
            .StartAsync();

        _previousHost = AppHost.Current;
        AppHost.Current = Host.Services;
    }

    public async ValueTask DisposeAsync()
    {
        AppHost.Current = _previousHost;
        if (Host is not null) await Host.DisposeAsync();
        if (Wire is not null) await Wire.DisposeAsync();
    }

    /// <summary>The bytes the oracle holds at <paramref name="physicalKey"/> in the profile's bucket, or null.</summary>
    public byte[]? Physical(string physicalKey)
        => Wire.Store.TryGet(Bucket, physicalKey, out var stored) ? stored.Data : null;
}
