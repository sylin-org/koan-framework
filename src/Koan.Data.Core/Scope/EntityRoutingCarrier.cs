using System.Text;
using Koan.Core.Context;

namespace Koan.Data.Core.Scope;

/// <summary>
/// Durable context carrier for <see cref="EntityContext"/> routing axes (<c>Source</c>, <c>Adapter</c>, <c>Partition</c>).
/// Intentionally excludes <c>Transaction</c>, <c>TransactionCoordinator</c>, and <c>CacheBehavior</c> across durable hops.
/// </summary>
public sealed class EntityRoutingCarrier : IKoanContextCarrier
{
    private const string VersionPrefix = "v1:";

    public string AxisKey => "koan:data-route";

    public ContextIngressTrust MinimumIngressTrust => ContextIngressTrust.Authenticated;

    public IReadOnlyList<string> ScopeDimensions => [];

    public string? Capture()
    {
        var current = EntityContext.Current;
        if (current is null) return null;

        var hasSource = !string.IsNullOrWhiteSpace(current.Source);
        var hasAdapter = !string.IsNullOrWhiteSpace(current.Adapter);
        var hasPartition = !string.IsNullOrWhiteSpace(current.Partition);
        if (!hasSource && !hasAdapter && !hasPartition) return null;

        var sb = new StringBuilder(VersionPrefix);
        var first = true;
        if (hasSource)
        {
            sb.Append("s=").Append(Uri.EscapeDataString(current.Source!));
            first = false;
        }
        if (hasAdapter)
        {
            if (!first) sb.Append('&');
            sb.Append("a=").Append(Uri.EscapeDataString(current.Adapter!));
            first = false;
        }
        if (hasPartition)
        {
            if (!first) sb.Append('&');
            sb.Append("p=").Append(Uri.EscapeDataString(current.Partition!));
        }

        return sb.ToString();
    }

    public string? CaptureRequired(string dimensionId, string value) => null;

    public IDisposable Restore(string captured)
    {
        if (string.IsNullOrEmpty(captured) || !captured.StartsWith(VersionPrefix, StringComparison.Ordinal))
            throw new FormatException("Malformed or unsupported data-route carrier payload.");

        var body = captured[VersionPrefix.Length..];
        if (body.Length == 0)
            throw new FormatException("Malformed data-route carrier payload: empty routing fields.");

        string? source = null;
        string? adapter = null;
        string? partition = null;
        var seenSource = false;
        var seenAdapter = false;
        var seenPartition = false;

        var segments = body.Split('&');
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            var eq = segment.IndexOf('=');
            if (eq <= 0 || eq == segment.Length - 1 || segment.IndexOf('=', eq + 1) >= 0)
                throw new FormatException("Malformed data-route carrier payload segment.");

            var key = segment[..eq];
            var rawValue = segment[(eq + 1)..];
            if (!HasValidPercentEncoding(rawValue))
                throw new FormatException("Malformed percent-encoding in data-route carrier payload.");

            var decoded = Uri.UnescapeDataString(rawValue);
            if (string.IsNullOrWhiteSpace(decoded))
                throw new FormatException("Empty routing value in data-route carrier payload.");

            switch (key)
            {
                case "s":
                    if (seenSource) throw new FormatException("Duplicate 's' field in data-route carrier payload.");
                    seenSource = true;
                    source = decoded;
                    break;
                case "a":
                    if (seenAdapter) throw new FormatException("Duplicate 'a' field in data-route carrier payload.");
                    seenAdapter = true;
                    adapter = decoded;
                    break;
                case "p":
                    if (seenPartition) throw new FormatException("Duplicate 'p' field in data-route carrier payload.");
                    seenPartition = true;
                    partition = decoded;
                    break;
                default:
                    throw new FormatException($"Unknown field '{key}' in data-route carrier payload.");
            }
        }

        if (source is not null && adapter is not null)
            throw new FormatException("Data-route carrier payload cannot specify both source and adapter.");

        if (source is null && adapter is null && partition is null)
            throw new FormatException("Data-route carrier payload contains no routing values.");

        return EntityContext.With(
            source: source ?? "",
            adapter: adapter ?? "",
            partition: partition ?? "",
            preserveTransaction: false,
            clearCacheBehavior: true);
    }

    public IDisposable Suppress()
    {
        var current = EntityContext.Current;
        if (current is not null &&
            (current.Source is not null ||
             current.Adapter is not null ||
             current.Partition is not null ||
             current.CacheBehavior is not null))
        {
            return EntityContext.With(
                source: "",
                adapter: "",
                partition: "",
                preserveTransaction: false,
                clearCacheBehavior: true);
        }

        return NoopScope.Instance;
    }

    private static bool HasValidPercentEncoding(string value)
    {
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '%') continue;
            if (i + 2 >= value.Length || !Uri.IsHexDigit(value[i + 1]) || !Uri.IsHexDigit(value[i + 2]))
                return false;
            i += 2;
        }
        return true;
    }

    private sealed class NoopScope : IDisposable
    {
        internal static readonly NoopScope Instance = new();
        public void Dispose() { }
    }
}
