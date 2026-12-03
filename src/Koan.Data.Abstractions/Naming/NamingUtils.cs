namespace Koan.Data.Abstractions.Naming;

public static class NamingUtils
{
    /// <summary>
    /// Deterministic short hash (lowercase hex) of an arbitrary string, for collision-resistant identifier
    /// disambiguation (namespace folding, length-overflow clamping). Stable across processes/runs.
    /// </summary>
    public static string ShortHash(string value, int hexChars = 8)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value ?? ""));
        var byteCount = System.Math.Clamp((hexChars + 1) / 2, 1, bytes.Length);
        return System.Convert.ToHexString(bytes, 0, byteCount).ToLowerInvariant()[..hexChars];
    }

    /// <summary>UTF-8 byte length of <paramref name="value"/> — identifier limits are byte-based.</summary>
    public static int ByteLength(string value) => System.Text.Encoding.UTF8.GetByteCount(value ?? "");

    /// <summary>Truncate <paramref name="value"/> so its UTF-8 byte length does not exceed <paramref name="maxBytes"/>.</summary>
    public static string TrimToBytes(string value, int maxBytes)
    {
        if (string.IsNullOrEmpty(value) || ByteLength(value) <= maxBytes) return value ?? "";
        var take = System.Math.Min(value.Length, maxBytes);
        while (take > 0 && ByteLength(value[..take]) > maxBytes) take--;
        return value[..take];
    }

}
