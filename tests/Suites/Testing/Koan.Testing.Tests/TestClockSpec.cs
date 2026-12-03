using AwesomeAssertions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Koan.Testing.Tests;

/// <summary>
/// <see cref="TestClock.AdvanceUntil(FakeTimeProvider, Func{bool}, TimeSpan, TimeSpan, CancellationToken)"/>: time moves
/// in steps until the condition holds, a wait completes only once the clock has passed it, and a condition that never
/// holds fails at the cap.
/// </summary>
public sealed class TestClockSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_worker_waiting_on_the_clock_runs_once_the_clock_passes_its_interval_whenever_it_reaches_the_wait()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        using var worker = new Ticking(time, TimeSpan.FromMinutes(5));
        await worker.StartAsync(Ct);
        try
        {
            var advanced = await time.AdvanceUntil(() => worker.Ticks >= 2, TimeSpan.FromMinutes(1), TimeSpan.FromHours(1), Ct);

            advanced.Should().BeGreaterThanOrEqualTo(TimeSpan.FromMinutes(10), "two ticks are two intervals on the clock");
        }
        finally
        {
            await worker.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task A_timeout_on_the_clock_fires_only_after_the_clock_has_moved_past_it()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var timeout = Task.Delay(TimeSpan.FromSeconds(30), time, Ct);

        var advanced = await time.AdvanceUntil(() => timeout.IsCompleted, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1), Ct);

        advanced.Should().Be(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task A_condition_that_already_holds_moves_nothing()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UnixEpoch);

        (await time.AdvanceUntil(() => true, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), Ct)).Should().Be(TimeSpan.Zero);
        time.GetUtcNow().Should().Be(DateTimeOffset.UnixEpoch);
    }

    [Fact]
    public async Task A_condition_that_never_holds_fails_at_the_cap()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UnixEpoch);

        var advance = () => time.AdvanceUntil(static () => ValueTask.FromResult(false), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), Ct);

        (await advance.Should().ThrowAsync<TimeoutException>()).WithMessage("*00:00:05*");
        time.GetUtcNow().Should().Be(DateTimeOffset.UnixEpoch.AddSeconds(5));
    }

    private sealed class Ticking(TimeProvider time, TimeSpan interval) : BackgroundService
    {
        private int _ticks;

        public int Ticks => Volatile.Read(ref _ticks);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    await Task.Delay(interval, time, stoppingToken);
                    Interlocked.Increment(ref _ticks);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
        }
    }
}
