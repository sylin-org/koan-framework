using System.Security.Cryptography;
using System.Text;

namespace Koan.Data.Connector.CouchDb;

/// <summary>
/// The single tolerant reader for CouchDB endpoints, Basic tokens, and bounded injective database names.
/// </summary>
internal static class CouchDbEndpoint
{
    public static bool IsAuto(string? value)
        => string.IsNullOrWhiteSpace(value) ||
           string.Equals(value.Trim(), "auto", StringComparison.OrdinalIgnoreCase);

    public static (Uri HttpEndpoint, string? UserId, string? Password) Parse(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) &&
            uri.Scheme is "couchdb" or "http" or "https")
        {
            var scheme = uri.Scheme == "couchdb" ? "http" : uri.Scheme;
            var builder = new UriBuilder(uri)
            {
                Scheme = scheme,
                UserName = string.Empty,
                Password = string.Empty
            };
            if (uri.Scheme == "couchdb" && uri.Port < 0)
                builder.Port = Infrastructure.Constants.DefaultPort;

            string? user = null;
            string? password = null;
            if (!string.IsNullOrEmpty(uri.UserInfo))
            {
                var parts = uri.UserInfo.Split(':', 2);
                user = Uri.UnescapeDataString(parts[0]);
                password = parts.Length == 2 ? Uri.UnescapeDataString(parts[1]) : null;
            }
            return (builder.Uri, user, password);
        }

        throw new ArgumentException(
            $"The CouchDB endpoint '{value}' is neither a couchdb:// URI nor an http(s) URL.",
            nameof(value));
    }

    public static string? BasicToken(string? userId, string? password)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return null;
        return Convert.ToBase64String(Encoding.UTF8.GetBytes($"{userId}:{password ?? string.Empty}"));
    }

    /// <summary>
    /// Maps <c>(collection, databasePrefix)</c> injectively to a legal bounded CouchDB database name
    /// (<c>^[a-z][a-z0-9_$()+/-]*$</c>, at most 77 bytes).
    /// </summary>
    public static string DatabaseFor(string collection, string? databasePrefix = null)
    {
        var col = collection ?? string.Empty;
        var prefix = databasePrefix?.Trim() ?? string.Empty;
        var hashInput = Encoding.UTF8.GetBytes($"{prefix}\0{col}");
        var digest = SHA256.HashData(hashInput);
        var hash16 = Convert.ToHexStringLower(digest.AsSpan(0, 8));

        var raw = string.IsNullOrEmpty(prefix) ? col : $"{prefix}_{col}";
        var stem = new StringBuilder(Math.Min(raw.Length + 2, 60));
        var lastUnderscore = false;

        foreach (var ch in raw)
        {
            var lower = char.ToLowerInvariant(ch);
            if ((lower is >= 'a' and <= 'z') || (lower is >= '0' and <= '9'))
            {
                stem.Append(lower);
                lastUnderscore = false;
            }
            else if (!lastUnderscore && stem.Length > 0)
            {
                stem.Append('_');
                lastUnderscore = true;
            }

            if (stem.Length >= 60)
                break;
        }

        while (stem.Length > 0 && stem[^1] == '_')
            stem.Length--;

        if (stem.Length == 0 || stem[0] is not (>= 'a' and <= 'z'))
            stem.Insert(0, "d_");

        if (stem.Length > 60)
            stem.Length = 60;

        while (stem.Length > 0 && stem[^1] == '_')
            stem.Length--;

        if (stem.Length == 0)
            stem.Append('d');

        return $"{stem}_{hash16}";
    }
}
