using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;

namespace Koan.Data.Vector.Tools;

/// <summary>
/// Canonical vector metadata values, reserved-prefix enforcement, byte estimation, and path hashing (vector §5).
/// </summary>
public static class VectorCanonicalValues
{
    public const string LogicalIdMetadataKey = "__koan_id";

    private static readonly IReadOnlyDictionary<string, object?> EmptyBag =
        new Dictionary<string, object?>(StringComparer.Ordinal);

    public static void RejectReservedKeys(DataObject? metadata, string reservedPrefix)
    {
        if (metadata is null) return;
        for (var i = 0; i < metadata.Properties.Count; i++)
        {
            var property = metadata.Properties[i];
            if (property.Name.StartsWith(reservedPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"Vector metadata key '{property.Name}' uses reserved prefix '{reservedPrefix}'. Remove framework-managed keys from metadata.");

            if (property.Value is DataObject nested)
                RejectReservedKeys(nested, reservedPrefix);
            else if (property.Value is DataArray array)
                RejectReservedInArray(array, reservedPrefix);
        }
    }

    public static DataObject? StripReservedKeys(DataObject? metadata, string reservedPrefix)
    {
        if (metadata is null) return null;
        List<DataProperty>? kept = null;
        for (var i = 0; i < metadata.Properties.Count; i++)
        {
            var property = metadata.Properties[i];
            if (property.Name.StartsWith(reservedPrefix, StringComparison.OrdinalIgnoreCase)) continue;
            kept ??= new List<DataProperty>(metadata.Properties.Count);
            kept.Add(property);
        }

        return kept is { Count: > 0 } ? VectorMetadata.Clone(new DataObject(kept)) : null;
    }

    public static string? TryReadLogicalId(DataObject? metadata)
    {
        if (metadata is null) return null;
        for (var i = 0; i < metadata.Properties.Count; i++)
        {
            var property = metadata.Properties[i];
            if (string.Equals(property.Name, LogicalIdMetadataKey, StringComparison.Ordinal) &&
                property.Value is string id)
                return id;
        }
        return null;
    }

    public static int EstimateWriteItemBytes(VectorWriteItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Encoding.UTF8.GetByteCount(item.Id.Value) +
               (item.Embedding.Length * sizeof(float)) +
               EstimateMetadataBytes(item.Metadata);
    }

    public static int EstimateMetadataBytes(DataObject? metadata) => EstimateValueBytes(metadata);

    public static IReadOnlyDictionary<string, object?> ToMetadataBag(DataObject? data)
    {
        if (data is null) return EmptyBag;
        var bag = new Dictionary<string, object?>(data.Properties.Count, StringComparer.Ordinal);
        foreach (var property in data.Properties)
        {
            if (!bag.TryAdd(property.Name, BagValue(property.Value)))
                throw new InvalidOperationException(
                    $"Vector metadata property '{property.Name}' is duplicated. Metadata filter names must be unambiguous.");
        }
        return bag;
    }

    public static object? ToIndexedValue(object? value, IndexedValueForm form)
    {
        if (form == IndexedValueForm.Native || value is null) return value;
        return value switch
        {
            string s => s,
            bool b => b ? "true" : "false",
            sbyte n => n.ToString(CultureInfo.InvariantCulture),
            byte n => n.ToString(CultureInfo.InvariantCulture),
            short n => n.ToString(CultureInfo.InvariantCulture),
            ushort n => n.ToString(CultureInfo.InvariantCulture),
            int n => n.ToString(CultureInfo.InvariantCulture),
            uint n => n.ToString(CultureInfo.InvariantCulture),
            long n => n.ToString(CultureInfo.InvariantCulture),
            ulong n => n.ToString(CultureInfo.InvariantCulture),
            float f => f.ToString("R", CultureInfo.InvariantCulture),
            double d => d.ToString("R", CultureInfo.InvariantCulture),
            decimal m => m.ToString(CultureInfo.InvariantCulture),
            Guid g => g.ToString("D"),
            DateOnly d => d.ToString("O", CultureInfo.InvariantCulture),
            TimeOnly t => t.ToString("O", CultureInfo.InvariantCulture),
            DateTime dt => dt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            DateTimeOffset dto => dto.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            TimeSpan ts => ts.ToString("c", CultureInfo.InvariantCulture),
            byte[] bytes => Convert.ToBase64String(bytes),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture)
        };
    }

    public static string FieldPathHash(FieldPath path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var joined = string.Join('.', path.Segments);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(joined)))[..16];
    }

    private static void RejectReservedInArray(DataArray array, string reservedPrefix)
    {
        foreach (var item in array.Items)
        {
            if (item is DataObject obj) RejectReservedKeys(obj, reservedPrefix);
            else if (item is DataArray inner) RejectReservedInArray(inner, reservedPrefix);
        }
    }

    private static int EstimateValueBytes(object? value) => value switch
    {
        null => 0,
        string text => Encoding.UTF8.GetByteCount(text),
        byte[] bytes => bytes.Length,
        DataObject data => data.Properties.Sum(static property =>
            Encoding.UTF8.GetByteCount(property.Name) + EstimateValueBytes(property.Value)),
        DataArray array => array.Items.Sum(EstimateValueBytes),
        _ => 16
    };

    private static object? BagValue(object? value) => value switch
    {
        DataObject data => ToMetadataBag(data),
        DataArray array => array.Items.Select(BagValue).ToArray(),
        byte[] bytes => bytes.ToArray(),
        _ => value
    };
}
