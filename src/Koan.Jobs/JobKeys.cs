using System.Security.Cryptography;
using System.Text;

namespace Koan.Jobs;

/// <summary>Row identities Jobs derives from business keys (JOBS-0010). A key of any length or alphabet becomes a short
/// fixed-length id every store can index and compare, so one key always addresses one row.</summary>
internal static class JobKeys
{
    /// <summary><paramref name="prefix"/> followed by the lowercase hex SHA-256 of <paramref name="key"/>.</summary>
    public static string Of(string prefix, string key)
        => prefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    /// <summary>The scope a captured context bag gives its jobs: one canonical, unambiguous string (null for no context),
    /// stored on the row so a read filters by it and a singleton id derives from it. The same bag always renders the same
    /// scope; two different bags never do.</summary>
    public static string? Scope(IReadOnlyDictionary<string, string>? carrier)
        => carrier is null || carrier.Count == 0
            ? null
            : string.Join('&', carrier.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));

    /// <summary>The work id of a type-level trigger's singleton under <paramref name="scope"/>: the shared id when no
    /// context is captured, a scope-derived id otherwise, so one context's trigger never holds another's exclusivity.</summary>
    public static string SingletonId(string? scope)
        => scope is null
            ? Infrastructure.Constants.Work.SingletonId
            : Of(Infrastructure.Constants.Work.SingletonId + ":", scope);

    /// <summary>True when <paramref name="workId"/> names a type-level trigger's singleton, in any scope.</summary>
    public static bool IsSingletonId(string workId)
        => workId.StartsWith(Infrastructure.Constants.Work.SingletonId, StringComparison.Ordinal);

    /// <summary>A name-based GUID (version 8) from the SHA-256 of <paramref name="prefix"/> and <paramref name="key"/> —
    /// a fixed-width key every store indexes, SQL Server's computed-column indexes included.</summary>
    public static Guid GuidOf(string prefix, string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(prefix + key)).AsSpan(0, 16).ToArray();
        hash[7] = (byte)((hash[7] & 0x0F) | 0x80);   // version 8: custom, name-derived
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);   // RFC 4122 variant
        return new Guid(hash);
    }
}
