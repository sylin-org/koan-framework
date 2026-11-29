namespace Koan.Storage.Connector.S3.Tests.Oracle;

/// <summary>
/// The parts of an HTTP request that Signature Version 4 covers, as they arrived on the wire: method, raw
/// (percent-encoded) path, decoded query parameters, headers (case-insensitive), and the SHA-256 of the body.
/// </summary>
public sealed record S3SignedRequest(
    string Method,
    string RawPath,
    IReadOnlyList<KeyValuePair<string, string>> Query,
    IReadOnlyDictionary<string, string> Headers,
    string BodySha256)
{
    public string? Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;

    public string? QueryValue(string name)
    {
        foreach (var (key, value) in Query)
        {
            if (string.Equals(key, name, StringComparison.Ordinal)) return value;
        }

        return null;
    }
}
