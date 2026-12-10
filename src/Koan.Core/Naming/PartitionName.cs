namespace Koan.Core.Naming;

/// <summary>
/// The one spelling of a partition (ARCH-0159). A partition is one name however it is cased or padded:
/// <c>"Acme"</c>, <c>"acme"</c> and <c>" acme "</c> are the same partition on every store, in every cache key and in
/// every record that names it. The ambient context normalizes what it is given, and anything that takes a partition
/// from elsewhere (a parameter, a stored record, a query) normalizes through here before using it as an identity.
/// </summary>
public static class PartitionName
{
    /// <summary>The partition's one spelling: trimmed and lower case; null when there is none.</summary>
    public static string? Normalize(string? partition)
        => string.IsNullOrWhiteSpace(partition) ? null : partition.Trim().ToLowerInvariant();
}
