using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Koan.Data.Vector.Abstractions.Stores;

namespace Koan.Data.Vector.Tools;

/// <summary>Issues deterministic physical <see cref="StorageId"/> values from logical key, space, and scope (vector §3.4).</summary>
public static class VectorStorageIds
{
    private static readonly Guid UuidNamespace = new("6b4b7a44-5b6d-4f0b-9f12-2d8a7a1a8c41");
    private static readonly byte[] NamespaceNetworkBytes = ToBigEndianBytes(UuidNamespace);

    public static StorageId Issue<TKey>(VectorSpace space, TKey key, StorageIdForm form)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(space);
        var logical = FormatKey(key);
        var composite = string.Concat(
            space.Container.Value,
            "\u001f",
            space.Plan.Name,
            "\u001f",
            space.ScopeIdentity,
            "\u001f",
            logical);

        var physical = form.Kind switch
        {
            StorageIdKind.Any => composite,
            StorageIdKind.Uuid => IssueUuidV5(composite).ToString("D"),
            StorageIdKind.Hex => IssueHex(composite, form.HexLength),
            _ => throw new ArgumentOutOfRangeException(nameof(form))
        };

        return new StorageId(physical, logical);
    }

    public static string FormatKey<TKey>(TKey key) where TKey : notnull => key switch
    {
        string text => text,
        Guid guid => guid.ToString("D"),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
        _ => key.ToString() ?? string.Empty
    };

    public static TKey ParseKey<TKey>(string text) where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(text);
        if (typeof(TKey) == typeof(string)) return (TKey)(object)text;
        if (typeof(TKey) == typeof(Guid)) return (TKey)(object)Guid.Parse(text, CultureInfo.InvariantCulture);
        if (typeof(TKey) == typeof(int)) return (TKey)(object)int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
        if (typeof(TKey) == typeof(long)) return (TKey)(object)long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
        if (typeof(TKey) == typeof(uint)) return (TKey)(object)uint.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
        if (typeof(TKey) == typeof(ulong)) return (TKey)(object)ulong.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
        if (typeof(TKey) == typeof(short)) return (TKey)(object)short.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
        if (typeof(TKey) == typeof(ushort)) return (TKey)(object)ushort.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
        if (typeof(TKey) == typeof(byte)) return (TKey)(object)byte.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
        if (typeof(TKey) == typeof(sbyte)) return (TKey)(object)sbyte.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);

        return (TKey)Convert.ChangeType(text, typeof(TKey), CultureInfo.InvariantCulture);
    }

    private static string IssueHex(string composite, int length)
    {
        var hex = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(composite)));
        return hex[..length];
    }

    private static Guid IssueUuidV5(string composite)
    {
        var nameBytes = Encoding.UTF8.GetBytes(composite);
        var buffer = new byte[16 + nameBytes.Length];
        NamespaceNetworkBytes.CopyTo(buffer, 0);
        nameBytes.CopyTo(buffer, 16);

        Span<byte> hash = stackalloc byte[20];
        SHA1.HashData(buffer, hash);
        Span<byte> guid = stackalloc byte[16];
        hash[..16].CopyTo(guid);
        guid[6] = (byte)((guid[6] & 0x0F) | 0x50);
        guid[8] = (byte)((guid[8] & 0x3F) | 0x80);
        return FromBigEndianBytes(guid);
    }

    private static byte[] ToBigEndianBytes(Guid value)
    {
        var bytes = value.ToByteArray();
        SwapGuidByteOrder(bytes);
        return bytes;
    }

    private static Guid FromBigEndianBytes(Span<byte> bytes)
    {
        SwapGuidByteOrder(bytes);
        return new Guid(bytes);
    }

    private static void SwapGuidByteOrder(Span<byte> bytes)
    {
        (bytes[0], bytes[3]) = (bytes[3], bytes[0]);
        (bytes[1], bytes[2]) = (bytes[2], bytes[1]);
        (bytes[4], bytes[5]) = (bytes[5], bytes[4]);
        (bytes[6], bytes[7]) = (bytes[7], bytes[6]);
    }
}
