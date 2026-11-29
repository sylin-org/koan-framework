using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Koan.Data.Connector.DynamoDb.Infrastructure;

namespace Koan.Data.Connector.DynamoDb.Runtime;

/// <summary>
/// Maps a source prefix plus the framework's resolved storage name (which already composes the ambient
/// partition) onto DynamoDB's table grammar: <c>[a-zA-Z0-9_.-]</c>, 3–255 characters, case-sensitive.
/// Sanitizing alone is lossy (<c>orders#a</c>, <c>orders.a</c>, <c>orders_a</c> would collide), so the name
/// ends with a digest of the exact (prefix, container) pair, which keeps the mapping injective while the stem
/// stays readable in the console.
/// </summary>
internal static class DynamoDbTableNaming
{
    public static string TableFor(string container, string prefix)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(prefix);

        var canonical = string.Create(
            CultureInfo.InvariantCulture,
            $"{prefix.Length}:{prefix}\0{container.Length}:{container}");
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        var hash = Convert.ToHexStringLower(digest.AsSpan(0, Constants.Storage.TableHashBytes));

        var p = Sanitize(prefix, Constants.Storage.PrefixSegmentLength);
        var c = Sanitize(container, Constants.Storage.ContainerSegmentLength);
        var separator = Constants.Storage.TableSegmentSeparator;
        var stem = (p.Length, c.Length) switch
        {
            (> 0, > 0) => $"{p}{separator}{c}",
            (> 0, 0) => p,
            (0, > 0) => c,
            _ => Constants.Storage.EmptyStemMarker
        };

        return $"{stem}{separator}{hash}";
    }

    public static bool IsLegal(string table) =>
        table.Length is >= Constants.Storage.MinimumTableName and <= Constants.Storage.MaximumTableName &&
        table.All(IsLegalCharacter);

    private static bool IsLegalCharacter(char ch) =>
        char.IsAsciiLetterOrDigit(ch) || Constants.Storage.TableNameAllowedPunctuation.Contains(ch);

    private static string Sanitize(string value, int maxLength)
    {
        if (value.Length == 0) return string.Empty;
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
            builder.Append(IsLegalCharacter(ch) ? ch : Constants.Storage.TableSegmentSeparator);
        var trimmed = builder.ToString().Trim(Constants.Storage.TableSegmentSeparator);
        if (trimmed.Length > maxLength)
            trimmed = trimmed[..maxLength].TrimEnd(Constants.Storage.TableSegmentSeparator);
        return trimmed;
    }
}
