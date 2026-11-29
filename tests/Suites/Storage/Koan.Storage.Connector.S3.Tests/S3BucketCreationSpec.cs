using Koan.Storage.Connector.S3.Tests.Oracle;

namespace Koan.Storage.Connector.S3.Tests;

/// <summary>
/// STOR-0013 decision 2 under concurrency: with <c>AutoCreateBuckets</c> on, the one bucket creation that concurrent
/// writers share belongs to the provider. No single caller's cancellation cancels it for the others, a failed creation
/// is forgotten before anyone sees it fail so the next write asks again, and however many writers arrive while it is in
/// flight, exactly one <c>CreateBucket</c> crosses the wire. The oracle's <see cref="S3WireOracle.Intercept"/> holds or
/// fails the creation request so each case is decided by ordering, never by elapsed time.
/// </summary>
public sealed class S3BucketCreationSpec : IAsyncLifetime
{
    private const string Prefix = "create";
    private const int InternalError = 500;
    private const int ConcurrentWriters = 8;

    private readonly List<S3StorageProvider> _providers = [];
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private S3WireOracle? _oracle;

    private S3WireOracle Wire => _oracle ?? throw new InvalidOperationException("The oracle has not started.");

    public async ValueTask InitializeAsync() => _oracle = await S3WireOracle.Start();

    public async ValueTask DisposeAsync()
    {
        // A held request must never outlive the spec, whatever the spec's outcome was.
        _release.TrySetResult();
        foreach (var provider in _providers) provider.Dispose();
        if (_oracle is not null) await _oracle.DisposeAsync();
    }

    private S3StorageProvider Provider()
    {
        var provider = new S3StorageProvider(Microsoft.Extensions.Options.Options.Create(new S3StorageOptions
        {
            Endpoint = Wire.EndpointUrl,
            AccessKey = Wire.AccessKey,
            SecretKey = Wire.SecretKey,
            Region = Wire.Region,
            BucketPrefix = Prefix,
            AutoCreateBuckets = true,
            DiscoverEmulator = false,
        }));
        _providers.Add(provider);
        return provider;
    }

    private static string Bucket(string container) => $"{Prefix}-{container}";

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
    public async Task A_caller_that_cancels_while_the_bucket_is_being_created_does_not_cancel_it_for_another_writer()
    {
        var ct = TestContext.Current.CancellationToken;
        var creating = HoldCreateBucket();
        var provider = Provider();
        using var first = CancellationTokenSource.CreateLinkedTokenSource(ct);

        var abandoned = provider.Write("shared", "first.txt", new MemoryStream([1]), "text/plain", first.Token);
        await creating.WaitAsync(ct);
        var patient = provider.Write("shared", "second.txt", new MemoryStream([2]), "text/plain", ct);

        await first.CancelAsync();
        var abandon = () => abandoned;
        await abandon.Should().ThrowAsync<OperationCanceledException>("the first caller gave up its own wait");

        _release.TrySetResult();
        await patient;

        Wire.Store.TryGet(Bucket("shared"), "second.txt", out var stored).Should().BeTrue(
            "the creation the first caller started was shared work, and the second writer was still waiting on it");
        stored.Data.Should().Equal([2]);
        Wire.Store.TryGet(Bucket("shared"), "first.txt", out _).Should().BeFalse();
        CreationsOf("shared").Should().ContainSingle().Which.Status.Should().Be(200);
    }

    [Fact]
    public async Task A_bucket_creation_that_failed_is_retried_by_the_next_write_rather_than_replayed()
    {
        var ct = TestContext.Current.CancellationToken;
        var creations = 0;
        Wire.Intercept = (operation, _) => Task.FromResult<int?>(
            operation == S3Operation.CreateBucket && Interlocked.Increment(ref creations) == 1 ? InternalError : null);
        var provider = Provider();

        var failing = () => provider.Write("flaky", "one.txt", new MemoryStream([1]), "text/plain", ct);
        await failing.Should().ThrowAsync<Exception>("the oracle failed the first CreateBucket");
        Wire.Store.BucketExists(Bucket("flaky")).Should().BeFalse();

        await provider.Write("flaky", "two.txt", new MemoryStream([2]), "text/plain", ct);

        Wire.Store.TryGet(Bucket("flaky"), "two.txt", out _).Should().BeTrue();
        CreationsOf("flaky").Select(static entry => entry.Status).Should().Equal(
            new[] { InternalError, 200 },
            "the failed attempt was forgotten before it was reported, so the next write asked the wire again");
    }

    [Fact]
    public async Task Concurrent_writers_to_a_missing_bucket_send_exactly_one_CreateBucket()
    {
        var ct = TestContext.Current.CancellationToken;
        var creating = HoldCreateBucket();
        var provider = Provider();
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var writes = Enumerable.Range(0, ConcurrentWriters)
            .Select(index => Task.Run(async () =>
            {
                await go.Task;
                await provider.Write("crowd", $"w{index}.txt", new MemoryStream([(byte)index]), "text/plain", ct);
            }, ct))
            .ToArray();
        go.TrySetResult();

        // The creation is held on the wire: writers arriving meanwhile must join it, later ones must find it done.
        await creating.WaitAsync(ct);
        _release.TrySetResult();
        await Task.WhenAll(writes);

        for (var index = 0; index < ConcurrentWriters; index++)
        {
            Wire.Store.TryGet(Bucket("crowd"), $"w{index}.txt", out _).Should().BeTrue();
        }

        CreationsOf("crowd").Should().ContainSingle("concurrent writers share one creation attempt");
    }
}
