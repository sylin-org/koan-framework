using Koan.Core.Concurrency;
using Microsoft.Extensions.Time.Testing;

namespace Koan.Core.Tests.Concurrency;

/// <summary>One spec per property of the memo in core 5.1 of the adapter-convergence specs, and its two corrections.</summary>
public sealed class BoundedMemoSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Single_flight_many_concurrent_callers_run_one_factory()
    {
        var memo = new BoundedMemo<string, object>(capacity: 4);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runs = 0;

        var callers = Enumerable.Range(0, 64)
            .Select(_ => Task.Run(async () => await memo.Get("route", async (_, ct) =>
            {
                Interlocked.Increment(ref runs);
                await release.Task.WaitAsync(ct);
                return new object();
            }, Ct), Ct))
            .ToArray();
        await Task.Delay(50, Ct);
        release.SetResult();
        var values = await Task.WhenAll(callers);

        runs.Should().Be(1);
        values.Distinct().Should().ContainSingle();
    }

    [Fact]
    public async Task Single_flight_holds_for_synchronous_callers_on_many_threads()
    {
        var memo = new BoundedMemo<string, object>(capacity: 4);
        using var release = new ManualResetEventSlim();
        var runs = 0;

        var callers = Enumerable.Range(0, 16)
            .Select(_ => Task.Factory.StartNew(() => memo.Get("route", _ =>
            {
                Interlocked.Increment(ref runs);
                release.Wait(Ct);
                return new object();
            }), Ct, TaskCreationOptions.LongRunning, TaskScheduler.Default))
            .ToArray();
        await Task.Delay(50, Ct);
        release.Set();
        var values = await Task.WhenAll(callers);

        runs.Should().Be(1);
        values.Distinct().Should().ContainSingle();
    }

    [Fact]
    public async Task Async_factory_a_waiter_cancellation_ends_only_its_own_wait()
    {
        var memo = new BoundedMemo<string, string>(capacity: 4);
        var release = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runs = 0;
        Func<string, CancellationToken, ValueTask<string>> create = async (_, ct) =>
        {
            Interlocked.Increment(ref runs);
            return await release.Task.WaitAsync(ct);
        };

        var creator = memo.Get("catalog", create, Ct).AsTask();
        using var impatient = new CancellationTokenSource();
        var waiter = memo.Get("catalog", create, impatient.Token).AsTask();
        await impatient.CancelAsync();
        await FluentActions.Awaiting(() => waiter).Should().ThrowAsync<OperationCanceledException>();

        release.SetResult("models");
        (await creator).Should().Be("models");
        (await memo.Get("catalog", create, Ct)).Should().Be("models");
        runs.Should().Be(1);
    }

    [Fact]
    public async Task Async_factory_cancelled_by_its_creator_is_started_again_by_a_waiter()
    {
        var memo = new BoundedMemo<string, string>(capacity: 4);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runs = 0;
        Func<string, CancellationToken, ValueTask<string>> create = async (_, ct) =>
        {
            if (Interlocked.Increment(ref runs) == 1)
            {
                firstStarted.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }
            return "second run";
        };

        using var creatorToken = new CancellationTokenSource();
        var creator = memo.Get("catalog", create, creatorToken.Token).AsTask();
        await firstStarted.Task.WaitAsync(Ct);
        var waiter = memo.Get("catalog", create, Ct).AsTask();
        await creatorToken.CancelAsync();

        await FluentActions.Awaiting(() => creator).Should().ThrowAsync<OperationCanceledException>();
        (await waiter).Should().Be("second run");
        runs.Should().Be(2);
    }

    [Fact]
    public void At_capacity_the_least_recently_used_entry_is_evicted()
    {
        var memo = new BoundedMemo<string, string>(capacity: 2);
        var runs = new List<string>();
        string Create(string key)
        {
            runs.Add(key);
            return key.ToUpperInvariant();
        }

        memo.Get("a", Create);
        memo.Get("b", Create);
        memo.Get("a", Create).Should().Be("A");
        memo.Get("c", Create);

        memo.TryGet("b", out _).Should().BeFalse("b was the least recently used when c was admitted");
        memo.TryGet("a", out var a).Should().BeTrue();
        a.Should().Be("A");
        memo.Get("b", Create);
        runs.Should().Equal("a", "b", "c", "b");
    }

    [Fact]
    public async Task At_capacity_a_finished_entry_is_evicted_before_one_still_being_created()
    {
        var memo = new BoundedMemo<string, string>(capacity: 2);
        var release = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runsOfA = 0;
        Func<string, CancellationToken, ValueTask<string>> createA = async (_, ct) =>
        {
            Interlocked.Increment(ref runsOfA);
            return await release.Task.WaitAsync(ct);
        };

        var first = memo.Get("a", createA, Ct).AsTask();
        memo.Get("b", key => key);
        memo.Get("c", key => key);
        var second = memo.Get("a", createA, Ct).AsTask();
        release.SetResult("A");

        (await first).Should().Be("A");
        (await second).Should().Be("A");
        runsOfA.Should().Be(1, "a was the least recently used, but its creation was still running when c was admitted");
        memo.TryGet("b", out _).Should().BeFalse("b had finished, so it was evicted instead");
    }

    [Fact]
    public void Failed_factory_is_not_kept_by_default()
    {
        var memo = new BoundedMemo<string, string>(capacity: 2);
        var runs = 0;
        string Create(string _) => ++runs == 1 ? throw new InvalidOperationException("transient") : "ok";

        FluentActions.Invoking(() => memo.Get("bucket", Create))
            .Should().Throw<InvalidOperationException>().WithMessage("transient");
        memo.TryGet("bucket", out _).Should().BeFalse();
        memo.Get("bucket", Create).Should().Be("ok");
        runs.Should().Be(2);
    }

    [Fact]
    public async Task Failed_factory_is_kept_for_the_declared_time()
    {
        var time = new FakeTimeProvider();
        var memo = new BoundedMemo<string, string>(capacity: 2, keepFailuresFor: TimeSpan.FromMinutes(1), time: time);
        var runs = 0;
        Func<string, CancellationToken, ValueTask<string>> create = (_, _) => ++runs == 1
            ? ValueTask.FromException<string>(new InvalidOperationException("bucket missing"))
            : ValueTask.FromResult("ensured");

        await FluentActions.Awaiting(() => memo.Get("bucket", create, Ct).AsTask())
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("bucket missing");
        time.Advance(TimeSpan.FromSeconds(59));
        await FluentActions.Awaiting(() => memo.Get("bucket", create, Ct).AsTask())
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("bucket missing");
        runs.Should().Be(1, "the failure is the verdict until its time runs out");

        time.Advance(TimeSpan.FromSeconds(1));
        (await memo.Get("bucket", create, Ct)).Should().Be("ensured");
        runs.Should().Be(2);
    }

    [Fact]
    public void Entry_expires_its_declared_time_after_creation()
    {
        var time = new FakeTimeProvider();
        var memo = new BoundedMemo<string, int>(capacity: 2, expireAfter: TimeSpan.FromMinutes(5), time: time);
        var runs = 0;

        memo.Get("discovery", _ => ++runs).Should().Be(1);
        time.Advance(TimeSpan.FromMinutes(4));
        memo.Get("discovery", _ => ++runs).Should().Be(1);
        time.Advance(TimeSpan.FromMinutes(1));
        memo.TryGet("discovery", out _).Should().BeFalse();
        memo.Get("discovery", _ => ++runs).Should().Be(2);
    }

    [Fact]
    public async Task Lease_an_entry_evicted_while_rented_is_disposed_only_when_its_last_lease_returns()
    {
        var memo = new BoundedMemo<string, Resource>(capacity: 1);

        var first = await memo.Rent("client", Open, Ct);
        var second = await memo.Rent("client", Open, Ct);
        second.Value.Should().BeSameAs(first.Value);
        var client = first.Value;

        await using (await memo.Rent("other", Open, Ct)) { }
        client.Disposed.Should().BeFalse("two leases are still out after eviction");

        await first.DisposeAsync();
        await first.DisposeAsync();
        client.Disposed.Should().BeFalse("returning one lease twice counts once");

        await second.DisposeAsync();
        client.Disposed.Should().BeTrue();
        (await memo.Rent("client", Open, Ct)).Value.Should().NotBeSameAs(client);
    }

    [Fact]
    public async Task Forget_removes_an_entry_so_its_next_use_creates_it_again()
    {
        var memo = new BoundedMemo<string, object>(capacity: 4);
        var first = memo.Get("a", static _ => new object());

        memo.Forget("a").Should().BeTrue();
        memo.Forget("a").Should().BeFalse("nothing is held for it any more");
        memo.Get("a", static _ => new object()).Should().NotBeSameAs(first);

        var rented = new BoundedMemo<string, Resource>(capacity: 4);
        var held = await rented.Rent("r", Open, Ct);
        rented.Forget("r").Should().BeTrue();
        held.Value.Disposed.Should().BeFalse("a leased value outlives its entry");
        var client = held.Value;
        await held.DisposeAsync();
        client.Disposed.Should().BeTrue("the last lease of a forgotten value disposes it");
    }

    [Fact]
    public async Task Lease_an_evicted_value_no_lease_holds_is_disposed_at_eviction_and_the_memo_disposes_the_rest()
    {
        var memo = new BoundedMemo<string, Resource>(capacity: 1);
        var evicted = await Rented(memo, "a");

        var held = await memo.Rent("b", Open, Ct);
        evicted.Disposed.Should().BeTrue();

        var idle = await Rented(memo, "c");
        held.Value.Disposed.Should().BeFalse();
        await memo.DisposeAsync();
        idle.Disposed.Should().BeTrue();
        held.Value.Disposed.Should().BeFalse("a value still leased outlives the memo until it is returned");
        await held.DisposeAsync();
        held.Value.Disposed.Should().BeTrue();
    }

    [Fact]
    public async Task A_value_taken_with_Get_is_never_disposed_and_a_key_is_not_both_read_and_rented()
    {
        var memo = new BoundedMemo<string, Resource>(capacity: 1);
        var shared = memo.Get("a", _ => new Resource());
        memo.Get("b", _ => new Resource());
        shared.Disposed.Should().BeFalse();

        await FluentActions.Awaiting(() => memo.Rent("b", Open, Ct).AsTask())
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*Use one of Get or Rent per key*");
    }

    [Fact]
    public void A_creation_that_asks_for_its_own_key_fails_with_a_correction()
    {
        var memo = new BoundedMemo<string, string>(capacity: 2);
        var seenWhileCreating = true;

        FluentActions.Invoking(() => memo.Get("plan", key => memo.Get(key, _ => "never")))
            .Should().Throw<InvalidOperationException>().WithMessage("*asked the memo for that same key*");
        memo.Get("plan", key =>
        {
            seenWhileCreating = memo.TryGet(key, out _);
            return "minted";
        }).Should().Be("minted");
        seenWhileCreating.Should().BeFalse("a creation in this flow reads as absent");
    }

    [Fact]
    public async Task TryGet_waits_for_a_creation_in_progress_elsewhere()
    {
        var memo = new BoundedMemo<string, string>(capacity: 2);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        var creator = memo.Get("plan", async (_, ct) =>
        {
            started.SetResult();
            return await release.Task.WaitAsync(ct);
        }, Ct).AsTask();
        await started.Task.WaitAsync(Ct);
        var reader = Task.Run(() => memo.TryGet("plan", out var value) ? value : null, Ct);
        await Task.Delay(50, Ct);
        reader.IsCompleted.Should().BeFalse();

        release.SetResult("minted");
        (await reader).Should().Be("minted");
        (await creator).Should().Be("minted");
    }

    private static ValueTask<Resource> Open(string key, CancellationToken ct) => ValueTask.FromResult(new Resource());

    private static async Task<Resource> Rented(BoundedMemo<string, Resource> memo, string key)
    {
        await using var lease = await memo.Rent(key, Open, Ct);
        return lease.Value;
    }

    private sealed class Resource : IAsyncDisposable
    {
        public bool Disposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            Disposed.Should().BeFalse("the memo disposes a value once");
            Disposed = true;
            return default;
        }
    }
}
