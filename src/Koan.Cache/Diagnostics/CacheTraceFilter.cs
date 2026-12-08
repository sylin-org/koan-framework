using System;
using Koan.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.Cache.Diagnostics;

/// <summary>
/// Production debug hook for cache operations on a specific key. Set <c>KOAN_CACHE_TRACE_KEY</c> in the host's
/// configuration (the environment variable of that name reaches it through the standard hosts) to the cache key you
/// want to follow; all touches of that key emit verbose Information-level log lines from the cache pillar, with no
/// redeployment required.
/// </summary>
/// <remarks>
/// <para>
/// A filter is immutable and belongs to the host that composed it: <see cref="CacheInstrumentation"/> reads the key
/// once from its host's configuration, so two hosts in one process follow their own keys. The hot-path check stays a
/// single string compare.
/// </para>
/// <para>
/// Match semantics: exact-string ordinal compare. Wildcards are intentionally absent:
/// debugging is most useful when targeted to one suspect entry. For broader observability,
/// use the OpenTelemetry metrics + spans emitted by <see cref="CacheInstrumentation"/>.
/// </para>
/// </remarks>
public sealed class CacheTraceFilter
{
    /// <summary>The configuration key that names the traced cache key.</summary>
    public const string ConfigurationKey = "KOAN_CACHE_TRACE_KEY";

    /// <summary>A filter that traces nothing.</summary>
    public static CacheTraceFilter None { get; } = new(null);

    /// <summary>A filter that follows <paramref name="traceKey"/>; null or white space traces nothing.</summary>
    public CacheTraceFilter(string? traceKey)
    {
        TraceKey = string.IsNullOrWhiteSpace(traceKey) ? null : traceKey.Trim();
    }

    /// <summary>True when a trace key is configured.</summary>
    public bool IsEnabled => TraceKey is not null;

    /// <summary>The configured trace key, or null when none is.</summary>
    public string? TraceKey { get; }

    /// <summary>Reads the trace key from a host's configuration, with the source that supplied it.</summary>
    public static ConfigurationValue<string?> Read(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return Configuration.ReadWithSource<string?>(configuration, ConfigurationKey, null);
    }

    /// <summary>The filter a host's configuration declares; without a configuration nothing is traced.</summary>
    public static CacheTraceFilter From(IConfiguration? configuration)
        => configuration is null ? None : new CacheTraceFilter(Read(configuration).Value);

    /// <summary>True iff <paramref name="key"/> matches the configured trace key.</summary>
    public bool ShouldTrace(string key)
        => !string.IsNullOrEmpty(key) && TraceKey is not null && string.Equals(TraceKey, key, StringComparison.Ordinal);

    /// <summary>
    /// Emit a verbose Information-level line if <paramref name="key"/> matches the configured
    /// trace key. No-op otherwise. Use this from cache hot paths to gain key-specific visibility
    /// without flipping global log levels.
    /// </summary>
    public void LogIfTraced(ILogger logger, string key, string action, string? outcome = null)
    {
        if (!ShouldTrace(key)) return;
        logger.LogInformation("Koan.Cache TRACE key={Key} action={Action} outcome={Outcome}", key, action, outcome ?? "-");
    }
}
