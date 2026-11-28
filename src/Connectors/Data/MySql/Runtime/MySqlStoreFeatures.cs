using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Connector.MySql.Runtime;

/// <summary>What MySQL can hold, so the schema owner knows what to ask of it.</summary>
internal sealed class MySqlStoreFeatures : IRelationalStoreFeatures
{
    internal static readonly MySqlStoreFeatures Instance = new();

    private MySqlStoreFeatures() { }

    public string ProviderName => Infrastructure.Constants.Provider;

    public bool SupportsJsonFunctions => true;

    /// <summary>MySQL holds a <c>STORED</c> generated column per mapped scalar, computed on every write.</summary>
    public bool SupportsPersistedComputedColumns => true;

    public bool SupportsMappedIndexes => true;

    /// <summary>
    /// The index sits on the persisted column this store computes from the document, and reads resolve through
    /// that same column, so a query is served by the index without naming it.
    /// </summary>
    public bool SupportsRewriteFreeExpressionIndexes => true;

    public bool SupportsNativeTtl => false;

    /// <summary>
    /// MySQL and MariaDB keep a stored generated <c>LONGTEXT</c> column computed from the declared fields on every
    /// write and a <c>FULLTEXT</c> index over it (<see cref="MySqlLexical"/>).
    /// </summary>
    public bool SupportsLexicalIndex => true;

    // Numbers, dates and Guids get bounded column types; non-unique text and binary are held as longtext or
    // longblob with a 255-char prefix, which MySQL answers by seeking the prefix and then rechecking the full
    // column. Unique projected string columns are sized at varchar(512) with binary collation rather than
    // silently truncating uniqueness at 255 chars; unbounded longblob unique keys are refused explicitly.
}
