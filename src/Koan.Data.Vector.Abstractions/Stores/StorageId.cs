namespace Koan.Data.Vector.Abstractions.Stores;

/// <summary>Form in which a vector store holds point identities.</summary>
public enum StorageIdKind
{
    /// <summary>Any string identifier is accepted verbatim.</summary>
    Any,

    /// <summary>Canonical RFC 4122 UUIDv5 string (36 characters).</summary>
    Uuid,

    /// <summary>Fixed-length lowercase hexadecimal SHA-256 prefix.</summary>
    Hex
}

/// <summary>Declares how the vector layer issues <see cref="StorageId"/> values for a store.</summary>
public readonly record struct StorageIdForm
{
    private StorageIdForm(StorageIdKind kind, int hexLength)
    {
        Kind = kind;
        HexLength = hexLength;
    }

    public StorageIdKind Kind { get; }
    public int HexLength { get; }

    public static StorageIdForm Any { get; } = new(StorageIdKind.Any, 0);
    public static StorageIdForm Uuid { get; } = new(StorageIdKind.Uuid, 0);

    public static StorageIdForm Hex(int length)
    {
        if (length is < 1 or > 64)
            throw new ArgumentOutOfRangeException(nameof(length), length, "Hex StorageId length must be between 1 and 64.");
        return new(StorageIdKind.Hex, length);
    }
}

/// <summary>Framework-issued physical identity for one stored vector point.</summary>
public readonly record struct StorageId(string Value, string LogicalKey)
{
    public override string ToString() => Value;
}
