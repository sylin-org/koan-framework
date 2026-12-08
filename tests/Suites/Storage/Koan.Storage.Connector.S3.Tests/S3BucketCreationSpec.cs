using Koan.Core;
using Koan.Core.Failures;
using Koan.Storage.Abstractions;
using Koan.Storage.Connector.S3.Infrastructure;
using Koan.Storage.Connector.S3.Tests.Oracle;
using Koan.Storage.Infrastructure;
using Koan.Storage.Keys;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Storage.Connector.S3.Tests;

/// <summary>
/// Provisioning step P1 on S3 (ARCH-0151, storage layer 7), through the layer on a real <c>AddKoan()</c> host: a
/// missing bucket is created on its first write, once however many writers arrive, through core's provisioning gate;
/// in Production only with the store's consent. A creation that failed is not kept, so the next write asks again. The
/// oracle's <see cref="S3WireOracle.Intercept"/> holds or fails the creation request, so each case is decided by
/// ordering, never by elapsed time.
/// </summary>
public sealed class S3BucketCreationSpec : IAsyncLifetime
{
    private const string Profile = "p1";
    private const string Prefix = "create";
    private const int InternalError = 500;
    private const int ConcurrentWriters = 8;

    private readonly List<IntegrationHost> _hosts = [];
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private S3WireOracle? _oracle;

    private S3WireOracle Wire => _oracle ?? throw new InvalidOperationException("The oracle has not started.");

    // T4: open the test's host flow in the constructor, so the host InitializeAsync builds joins it.
    private readonly IDisposable _hostFlow = Koan.Core.Hosting.App.AppHost.OpenFlow();

    public async ValueTask InitializeAsync() => _oracle = await S3WireOracle.Start();

    public async ValueTask DisposeAsync()
    {
        // A held request must never outlive the spec, whatever the spec's outcome was.
        _release.TrySetResult();
        foreach (var host in _hosts) await host.DisposeAsync();
        if (_oracle is not null) await _oracle.DisposeAsync();
    }

    private async Task<IStorageService> Storage(string environment = "Test", bool consent = false)
    {
        var storage = StorageConstants.Constants.Configuration.Section;
        var profiles = $"{storage}:{StorageConstants.Constants.Configuration.Keys.Profiles}";
        var s3 = S3StorageConstants.Configuration.Section;
        var host = await KoanIntegrationHost.Configure()
            .WithEnvironment(environment)
            .WithSetting("Koan:Data:Sources:Default:Adapter", "inmemory")
            .WithSetting($"{storage}:{StorageConstants.Constants.Configuration.Keys.DefaultProfile}", Profile)
            .WithSetting($"{profiles}:{Profile}:Provider", S3StorageConstants.ProviderName)
            .WithSetting($"{profiles}:{Profile}:Container", "unused")
            .WithSetting($"{s3}:{nameof(S3StorageOptions.Endpoint)}", Wire.EndpointUrl)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.AccessKey)}", Wire.AccessKey)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.SecretKey)}", Wire.SecretKey)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.Region)}", Wire.Region)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.BucketPrefix)}", Prefix)
            .WithSetting($"{s3}:{nameof(S3StorageOptions.AllowProductionProvisioning)}", consent ? "true" : "false")
            .WithSetting($"{s3}:{nameof(S3StorageOptions.DiscoverEmulator)}", "false")
            .ConfigureServices(static services => services.AddKoan())
            .Start(TestContext.Current.CancellationToken);
        _hosts.Add(host);
        return host.Services.GetRequiredService<IStorageService>();
    }

    private static string Bucket(string container) => $"{Prefix}-{container}";

    // A raw service call has no subject; the host scope reaches the store under the logical key, tenancy referenced.
    private static async Task<StorageObject> Write(IStorageService storage, string container, string key, byte value, CancellationToken ct)
    {
        using (StorageScope.HostScoped()) return await storage.Put(Profile, container, key, new MemoryStream([value]), "text/plain", ct);
    }

    /// <summary>Holds every <c>CreateBucket</c> until <see cref="_release"/>; the returned task completes when one arrives.</summary>
    private Task HoldCreateBucket()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Wire.Intercept = async (operation, _) =>
        {
            if (operation != S3Operation.CreateBucket) return null;
            entered.TrySetResult();
            await _release.Task.ConfigureAwait(false);
            return null;
        };
        return entered.Task;
    }

    private IReadOnlyList<S3JournalEntry> CreationsOf(string container)
        => Wire.JournalOf(S3Operation.CreateBucket).Where(entry => entry.Bucket == Bucket(container)).ToArray();

    [Fact]
    public async Task Concurrent_writers_to_a_missing_bucket_send_exactly_one_CreateBucket()
    {
        var ct = TestContext.Current.CancellationToken;
        var storage = await Storage();
        var creating = HoldCreateBucket();
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var writes = Enumerable.Range(0, ConcurrentWriters)
            .Select(index => Task.Run(async () =>
            {
                await go.Task;
                await Write(storage, "crowd", $"w{index}.txt", (byte)index, ct);
            }, ct))
            .ToArray();
        go.TrySetResult();

        // The creation is held on the wire: writers arriving meanwhile must join it, later ones must find it done.
        // A writer that fails before the creation is held surfaces here instead of leaving the wait open.
        var first = await Task.WhenAny(creating, Task.WhenAll(writes));
        await first;
        _release.TrySetResult();
        await Task.WhenAll(writes);

        for (var index = 0; index < ConcurrentWriters; index++)
        {
            Wire.Store.TryGet(Bucket("crowd"), $"w{index}.txt", out _).Should().BeTrue();
        }

        CreationsOf("crowd").Should().ContainSingle("concurrent writers share one creation");
    }

    [Fact]
    public async Task A_bucket_known_present_is_not_asked_about_again()
    {
        var ct = TestContext.Current.CancellationToken;
        var storage = await Storage();

        await Write(storage, "known", "one.txt", 1, ct);
        await Write(storage, "known", "two.txt", 2, ct);

        Wire.JournalOf(S3Operation.HeadBucket).Count(entry => entry.Bucket == Bucket("known")).Should().Be(1);
        CreationsOf("known").Should().ContainSingle().Which.Status.Should().Be(200);
    }

    [Fact]
    public async Task A_bucket_creation_that_failed_is_asked_again_by_the_next_write()
    {
        var ct = TestContext.Current.CancellationToken;
        var creations = 0;
        Wire.Intercept = (operation, _) => Task.FromResult<int?>(
            operation == S3Operation.CreateBucket && Interlocked.Increment(ref creations) == 1 ? InternalError : null);
        var storage = await Storage();

        var failing = () => Write(storage, "flaky", "one.txt", 1, ct);
        await failing.Should().ThrowAsync<Exception>("the oracle failed the first CreateBucket");
        Wire.Store.BucketExists(Bucket("flaky")).Should().BeFalse();

        await Write(storage, "flaky", "two.txt", 2, ct);

        Wire.Store.TryGet(Bucket("flaky"), "two.txt", out _).Should().BeTrue();
        CreationsOf("flaky").Select(static entry => entry.Status).Should().Equal(
            new[] { InternalError, 200 },
            "a failed verdict is not kept, so the next write asked the wire again");
    }

    [Fact]
    public async Task In_Production_a_missing_bucket_is_refused_without_the_stores_consent_and_nothing_is_created()
    {
        var ct = TestContext.Current.CancellationToken;
        var storage = await Storage("Production");

        var act = () => Write(storage, "prod", "a.txt", 1, ct);

        var refused = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        refused.Kind.Should().Be(AdapterFailureKind.NotFound);
        refused.Message.Should().Contain(nameof(S3StorageOptions.AllowProductionProvisioning));
        CreationsOf("prod").Should().BeEmpty();
        Wire.Store.BucketExists(Bucket("prod")).Should().BeFalse();
    }

    [Fact]
    public async Task In_Production_the_stores_consent_creates_a_missing_bucket()
    {
        var ct = TestContext.Current.CancellationToken;
        var storage = await Storage("Production", consent: true);

        await Write(storage, "consented", "a.txt", 7, ct);

        Wire.Store.TryGet(Bucket("consented"), "a.txt", out var stored).Should().BeTrue();
        stored.Data.Should().Equal([7]);
    }

    [Fact]
    public async Task In_Production_a_bucket_that_exists_is_served_without_consent()
    {
        var ct = TestContext.Current.CancellationToken;
        await Write(await Storage(), "standing", "seed.txt", 1, ct);
        var production = await Storage("Production");

        await Write(production, "standing", "a.txt", 2, ct);

        Wire.Store.TryGet(Bucket("standing"), "a.txt", out _).Should().BeTrue();
        CreationsOf("standing").Should().ContainSingle("only the Test host created it");
    }
}
