using System;
using System.Collections.Generic;

namespace Koan.Core.Hosting.Bootstrap;

/// <summary>The stages of one host's startup, in the order they happen.</summary>
internal enum KoanStartupStage
{
    /// <summary>Module initialization began on the host's composition session.</summary>
    ComposeStarted,

    /// <summary>Module initialization finished; the constitution is registered.</summary>
    Composed,

    /// <summary>The built host ran runtime discovery and rendered its boot report.</summary>
    Discovered,

    /// <summary>The host reported <c>ApplicationStarted</c>.</summary>
    Started
}

/// <summary>
/// One host's startup timeline. Its composition session creates it and registers the instance into the host's
/// collection, so compose-time marks and runtime marks land on the same host and never on another.
/// </summary>
internal sealed class KoanStartupTimelineState
{
    private readonly object _sync = new();
    private readonly Dictionary<KoanStartupStage, DateTimeOffset> _marks = new();

    public void Mark(KoanStartupStage stage)
    {
        lock (_sync)
        {
            _marks.TryAdd(stage, DateTimeOffset.UtcNow);
        }
    }

    public DateTimeOffset? MarkOf(KoanStartupStage stage)
    {
        lock (_sync)
        {
            return _marks.TryGetValue(stage, out var value) ? value : null;
        }
    }

    public StartupTimelineSummary GetSummary()
    {
        var composeStarted = MarkOf(KoanStartupStage.ComposeStarted);
        var composed = MarkOf(KoanStartupStage.Composed);
        var discovered = MarkOf(KoanStartupStage.Discovered);
        var started = MarkOf(KoanStartupStage.Started);

        return new StartupTimelineSummary(
            Compose: Diff(composeStarted, composed),
            Discover: Diff(composed, discovered),
            Start: Diff(discovered, started),
            Total: Diff(composeStarted ?? composed ?? discovered, started ?? discovered ?? composed));
    }

    private static TimeSpan? Diff(DateTimeOffset? start, DateTimeOffset? end)
    {
        if (start is null || end is null)
        {
            return null;
        }

        var duration = end.Value - start.Value;
        return duration < TimeSpan.Zero ? TimeSpan.Zero : duration;
    }
}

/// <summary>Durations between the startup stages: compose, build through discovery, start, and their total.</summary>
internal readonly record struct StartupTimelineSummary(
    TimeSpan? Compose,
    TimeSpan? Discover,
    TimeSpan? Start,
    TimeSpan? Total)
{
    public bool HasValues
        => Compose.HasValue || Discover.HasValue || Start.HasValue || Total.HasValue;
}
