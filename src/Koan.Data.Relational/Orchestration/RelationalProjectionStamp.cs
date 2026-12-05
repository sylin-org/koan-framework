using System.Security.Cryptography;
using System.Text;
using Koan.Data.Abstractions;

namespace Koan.Data.Relational.Orchestration;

/// <summary>
/// Stable recipe stamp for projected computed columns (for example MySQL <c>GENERATED ALWAYS AS (...) STORED</c>).
/// Comparing the 12-hex-digit digest against the column's recorded stamp avoids fragile comparisons against
/// database-reformatted expressions.
/// </summary>
public static class RelationalProjectionStamp
{
    public const string Prefix = "koan-gen:";

    public static string For(IRelationalDialect dialect, RelationalColumnDefinition column)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(column);
        if (column.ProjectedFrom is not { } source) return string.Empty;
        var expression = dialect.ReadPath(source, MappingValueShape.Scalar, column.ClrType);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(expression)))[..12].ToLowerInvariant();
    }

    public static string? Parse(string? comment) =>
        comment is not null && comment.StartsWith(Prefix, StringComparison.Ordinal)
            ? comment[Prefix.Length..]
            : null;
}
