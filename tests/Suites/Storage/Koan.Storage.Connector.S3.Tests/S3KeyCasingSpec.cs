using Koan.Core;
using Koan.Storage.Abstractions;
using Koan.Storage.Connector.S3.Infrastructure;
using Koan.Storage.Connector.S3.Tests.Oracle;
using Koan.Storage.Infrastructure;
using Koan.Storage.Keys;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Storage.Connector.S3.Tests;

/// <summary>
/// Key casing on S3 (owner decision, 2026-12-03): keys are lower case by default, as on every store, and the key as the
/// caller gave it travels as user metadata; <see cref="S3StorageOptions.KeyCasing"/> = <c>AsGiven</c> keeps keys as
/// given, for a bucket that already holds mixed-case objects.
/// </summary>
public sealed class S3KeyCasingSpec : IAsyncLifetime
{
    private const string Profile = "casing";
    private const string Prefix = "casing";
    private readonly List<IntegrationHost> _hosts = [];
    private S3WireOracle? _oracle;

    private S3WireOracle Wire => _oracle ?? throw new InvalidOperationException("The oracle has not started.");

    // T4: open the test's host flow in the constructor, so the host InitializeAsync builds joins it.
    private readonly IDisposable _hostFlow = Koan.Core.Hosting.App.AppHost.OpenFlow();

    public async ValueTask InitializeAsync() => _oracle = await S3WireOracle.Start();

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts) await host.DisposeAsync();
        if (_oracle is not null) await _oracle.DisposeAsync();
    }

    private async Task<IStorageService> Storage(StorageNameCasing? casing)
    {
        var storage = StorageConstants.Constants.Configuration.Section;
        var profiles = $"{storage}:{StorageConstants.Constants.Configuration.Keys.Profiles}";
        var s3 = S3StorageConstants.Configuration.Section;
        var builder = KoanIntegrationHost.Configure()
            .WithSetting("Koan:Data:Sources:Default:Adapter", "inmemory")
            .WithSetting($"{storage}:{StorageConstants.Constants.Configuration.Keys.DefaultProfile}", Profile)
            .WithSetting($"{profiles}:{Profile}:Provider", S3StorageConstants.ProviderName)
            .WithSetting($"{profiles}:{Profile}:Container", "docs")
            .WithSetting($"{s3}:{nameof(S3StorageOptions.Endpoint)}", Wire.EndpointUrl)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.AccessKey)}", Wire.AccessKey)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.SecretKey)}", Wire.SecretKey)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.Region)}", Wire.Region)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.BucketPrefix)}", Prefix)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.DiscoverEmulator)}", "false");
        if (casing is { } given) builder = builder.WithSetting($"{s3}:{nameof(S3StorageOptions.KeyCasing)}", given.ToString());
        var host = await builder.ConfigureServices(static services => services.AddKoan()).Start(TestContext.Current.CancellationToken);
        _hosts.Add(host);
        return host.Services.GetRequiredService<IStorageService>();
    }

    private static async Task Put(IStorageService storage, string key, byte value)
    {
        using (StorageScope.HostScoped())
            await storage.Put(Profile, "docs", key, new MemoryStream([value]), "text/plain", TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task By_default_a_key_is_stored_lower_case_and_carries_the_name_as_given()
    {
        await Put(await Storage(casing: null), "Reports/Q1 Summary.PDF", 1);

        Wire.Store.TryGet($"{Prefix}-docs", "reports/q1 summary.pdf", out var stored).Should().BeTrue();
        Uri.UnescapeDataString(stored.GivenName!).Should().Be("Reports/Q1 Summary.PDF");
        Wire.Store.TryGet($"{Prefix}-docs", "Reports/Q1 Summary.PDF", out _).Should().BeFalse();
    }

    [Fact]
    public async Task AsGiven_keeps_two_keys_that_differ_only_in_case_distinct()
    {
        var storage = await Storage(StorageNameCasing.AsGiven);

        await Put(storage, "Mixed/Upper.txt", 1);
        await Put(storage, "mixed/upper.txt", 2);

        Wire.Store.TryGet($"{Prefix}-docs", "Mixed/Upper.txt", out var upper).Should().BeTrue();
        Wire.Store.TryGet($"{Prefix}-docs", "mixed/upper.txt", out var lower).Should().BeTrue();
        upper.Data.Should().Equal([1]);
        lower.Data.Should().Equal([2]);
    }
}
