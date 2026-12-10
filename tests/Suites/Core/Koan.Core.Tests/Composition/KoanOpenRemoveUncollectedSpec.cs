using AwesomeAssertions;
using Koan.Core.Composition;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Koan.Core.Tests;

/// <summary>
/// ARCH-0157 — "collected and empty" is not "collection failed". A host whose exposure collection failed marks the record failed,
/// and the start check then warns that open removals are unknown; the host starts. A record never set and never failed is empty,
/// not unknown, and says nothing.
/// </summary>
public sealed class KoanOpenRemoveUncollectedSpec
{
    [Fact]
    public async Task A_host_whose_exposure_collection_failed_warns_that_open_removals_are_unknown_and_starts()
    {
        var log = new RecordingLogger();
        var record = new KoanExposureRecord();
        record.Fail();

        await new KoanExposureStartCheck(record, log).StartAsync(CancellationToken.None);

        log.Warnings.Should().ContainSingle().Which.Should().Contain("could not be collected");
    }

    [Fact]
    public async Task A_host_whose_exposure_was_collected_empty_starts_and_says_nothing()
    {
        var log = new RecordingLogger();
        var record = new KoanExposureRecord();
        record.Set([]);

        record.Failed.Should().BeFalse();
        await new KoanExposureStartCheck(record, log).StartAsync(CancellationToken.None);

        log.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task A_record_never_set_and_never_failed_starts_and_says_nothing()
    {
        var log = new RecordingLogger();

        await new KoanExposureStartCheck(new KoanExposureRecord(), log).StartAsync(CancellationToken.None);

        log.Warnings.Should().BeEmpty();
    }

    private sealed class RecordingLogger : ILogger<KoanExposureStartCheck>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning) Warnings.Add(formatter(state, exception));
        }
    }
}
