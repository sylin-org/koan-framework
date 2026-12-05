using System.Data.Common;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Core.Scope;
using Koan.Data.Relational;

namespace Koan.Data.Connector.DuckDb.Runtime;

/// <summary>
/// DuckDB has one qualifier, the <c>main</c> schema. Like its SQLite sibling it reads columns through a
/// named subquery, writes scalars in DATA-0100's order-preserving form — with one engine-specific wrinkle:
/// BLOB columns surface as streams, which <see cref="ReadColumnValue"/> drains into the byte[] the mapping declares.
/// </summary>
internal sealed class DuckDbEntityPlan<TEntity, TKey> : RelationalEntityPlan<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    internal DuckDbEntityPlan(MappingPlan mapping, IRelationalDialect dialect, DataScopePlan scope)
        : base(mapping, scope, dialect, qualifier: null)
    {
        if (mapping.Container.Namespace.Count > 1 ||
            mapping.Container.Namespace.Count == 1 &&
            !string.Equals(mapping.Container.Namespace[0], "main", StringComparison.OrdinalIgnoreCase))
            throw new MappingCompilationException(mapping.Source, mapping.EntityType,
                "DuckDB mappings support the empty namespace or 'main'.");

        foreach (var identity in mapping.Identity.Parts)
        {
            var binding = mapping.Bindings.Single(candidate => candidate.Id == identity.Id);
            if (binding.PhysicalPath.IsNested || binding.Shape != MappingValueShape.Scalar)
                throw new MappingCompilationException(mapping.Source, mapping.EntityType,
                    "DuckDB identity components require scalar physical names.");
        }
    }

    /// <summary>
    /// Every statement this adapter writes aliases the table <c>koan_row</c> and addresses columns through
    /// it, including the expressions <see cref="DuckDbProvider.Read"/> produces.
    /// </summary>
    protected override string Project(string root) => $"koan_row.{Dialect.QuoteIdent(root)}";

    /// <summary>
    /// A scalar written to a real column, in the order-preserving form DATA-0100 defines, so that a filter —
    /// whose comparand is encoded the same way by <see cref="ComparableScalarEncoding.EncodeComparand"/> —
    /// compares like for like.
    /// </summary>
    protected override object? EncodeScalar(object? value) => ComparableScalarEncoding.EncodeComparand(value);

    /// <summary>DuckDB hands BLOB columns back as an unmanaged stream; the mapping expects the bytes.</summary>
    protected override object? ReadColumnValue(object? raw)
    {
        if (raw is UnmanagedMemoryStream stream)
        {
            using var _ = stream;
            if (stream.CanSeek) stream.Seek(0, SeekOrigin.Begin);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
        return raw;
    }

    /// <summary>
    /// DuckDB.NET's <see cref="DbDataReader.GetValue(int)"/> returns an <see cref="DateTimeKind.Unspecified"/>
    /// <see cref="DateTime"/> for <c>TIMESTAMPTZ</c> columns even though the stored instant is UTC; reading through
    /// <see cref="DbDataReader.GetFieldValue{T}(int)"/> as <see cref="DateTimeOffset"/> preserves the UTC offset
    /// without guessing a zone on naive <c>TIMESTAMP</c> columns.
    /// </summary>
    public override TEntity Hydrate(DbDataReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var row = new Dictionary<string, object?>(reader.FieldCount, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            if (reader.IsDBNull(i))
            {
                row[reader.GetName(i)] = null;
                continue;
            }
            row[reader.GetName(i)] = string.Equals(reader.GetDataTypeName(i), "TimestampTz", StringComparison.OrdinalIgnoreCase)
                ? reader.GetFieldValue<DateTimeOffset>(i)
                : ReadColumnValue(reader.GetValue(i));
        }
        return Hydrate(row);
    }
}
