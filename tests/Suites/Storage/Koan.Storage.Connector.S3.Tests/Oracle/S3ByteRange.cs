using System.Globalization;

namespace Koan.Storage.Connector.S3.Tests.Oracle;

/// <summary>
/// A single HTTP byte range (RFC 9110 §14.1.2) as S3 honours it: <c>bytes=a-b</c>, <c>bytes=a-</c>, or
/// <c>bytes=-n</c>. S3 serves one range; a header it cannot parse, or a multi-range request, is ignored and the
/// whole object is returned.
/// </summary>
public readonly record struct S3ByteRange(long First, long Last)
{
    private const string Unit = "bytes=";

    public long Length => Last - First + 1;

    public enum Outcome
    {
        /// <summary>No usable range header: serve the whole object (200).</summary>
        Whole,

        /// <summary>A satisfiable range (206 for GET).</summary>
        Partial,

        /// <summary>A syntactically valid range no byte of the object satisfies (416 InvalidRange).</summary>
        Unsatisfiable,
    }

    public static Outcome Resolve(string? header, long objectLength, out S3ByteRange range)
    {
        range = default;
        if (string.IsNullOrWhiteSpace(header) || !header.StartsWith(Unit, StringComparison.OrdinalIgnoreCase)) return Outcome.Whole;
        var spec = header[Unit.Length..].Trim();
        if (spec.Contains(',')) return Outcome.Whole;

        var dash = spec.IndexOf('-');
        if (dash < 0) return Outcome.Whole;
        var firstText = spec[..dash].Trim();
        var lastText = spec[(dash + 1)..].Trim();

        if (firstText.Length == 0)
        {
            // Suffix range: the final n bytes.
            if (!long.TryParse(lastText, NumberStyles.None, CultureInfo.InvariantCulture, out var suffix)) return Outcome.Whole;
            if (suffix == 0 || objectLength == 0) return Outcome.Unsatisfiable;
            range = new S3ByteRange(Math.Max(0, objectLength - suffix), objectLength - 1);
            return Outcome.Partial;
        }

        if (!long.TryParse(firstText, NumberStyles.None, CultureInfo.InvariantCulture, out var first)) return Outcome.Whole;
        long last;
        if (lastText.Length == 0)
        {
            last = objectLength - 1;
        }
        else if (!long.TryParse(lastText, NumberStyles.None, CultureInfo.InvariantCulture, out last) || last < first)
        {
            return Outcome.Whole;
        }

        if (first >= objectLength) return Outcome.Unsatisfiable;
        range = new S3ByteRange(first, Math.Min(last, objectLength - 1));
        return Outcome.Partial;
    }

    public string ContentRange(long objectLength)
        => $"bytes {First.ToString(CultureInfo.InvariantCulture)}-{Last.ToString(CultureInfo.InvariantCulture)}/{objectLength.ToString(CultureInfo.InvariantCulture)}";
}
