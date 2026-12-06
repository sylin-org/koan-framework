using System.Data.Common;
using System.Globalization;
using Koan.Data.Abstractions;
using Koan.Data.Relational.Ado;

namespace Koan.Data.Relational;

/// <summary>
/// Shared container paging, descriptor trait projection, schema shape inspection, and bounded record sampling for
/// relational <see cref="IDataSourceInspectorAdapter"/> implementations (Rel §5).
/// </summary>
public abstract class RelationalInspector(
    IRelationalDialect dialect,
    string source,
    bool sourceWritable) : IDataSourceInspectorAdapter
{
    protected readonly record struct CatalogListingQuery(
        string Sql,
        SqlParameters Parameters,
        Func<DbDataReader, (string? Schema, string Name, string Kind)> ReadRow);

    protected IRelationalDialect Dialect { get; } = dialect ?? throw new ArgumentNullException(nameof(dialect));
    protected string Source { get; } = source ?? throw new ArgumentNullException(nameof(source));
    protected bool SourceWritable { get; } = sourceWritable;

    public SourceInspectionCapabilities Capabilities =>
        SourceInspectionCapabilities.ListContainers | SourceInspectionCapabilities.ResolveAddress |
        SourceInspectionCapabilities.DescribeContainer | SourceInspectionCapabilities.SampleRecords;

    public virtual IDataSourceNativeInspector? Native => null;

    public async Task<SourceContainerBatch> Containers(
        int take,
        string? providerContinuation,
        CancellationToken ct = default)
    {
        if (take <= 0) throw new ArgumentOutOfRangeException(nameof(take));
        var offset = Continuation(providerContinuation);
        var query = CatalogQuery(take + 1, offset);
        await using var connection = await Open(ct).ConfigureAwait(false);
        var rows = await AdoCommands.QueryEntities(
            connection,
            query.Sql,
            query.Parameters,
            tx: null,
            query.ReadRow,
            ct,
            maxRows: null,
            cancelAtBound: false,
            Dialect.ParameterPrefix(),
            Dialect.StripParameterSigil).ConfigureAwait(false);

        var more = rows.Count > take;
        var count = more ? take : rows.Count;
        var containers = new List<StorageContainerDescriptor>(count);
        for (var index = 0; index < count; index++)
        {
            var row = rows[index];
            containers.Add(Descriptor(row.Schema, row.Name, row.Kind, shape: null));
        }

        return new SourceContainerBatch(
            containers,
            more ? StorageContainerPageCompletion.MoreAvailable : StorageContainerPageCompletion.Complete,
            more ? (offset + take).ToString(CultureInfo.InvariantCulture) : null);
    }

    public abstract Task<StorageContainerReference> Resolve(StorageAddress address, CancellationToken ct = default);

    public async Task<StorageContainerDescriptor> Describe(
        StorageContainerReference reference,
        CancellationToken ct = default)
    {
        var value = Require(reference);
        await using var connection = await Open(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        var table = Qualify(value.Address);
        command.CommandText = Dialect.Select switch
        {
            SelectShape.Top => $"SELECT TOP (0) * FROM {table}",
            SelectShape.Rows => $"SELECT * FROM {table} ROWS 1",
            _ => $"SELECT * FROM {table} LIMIT 0"
        };
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var schema = value.Address.Namespace.Count > 0 ? value.Address.Namespace[^1] : null;
        return Descriptor(schema, value.Address.Name, value.ProviderKind, RelationalNeutralReader.Describe(reader));
    }

    public async Task<INeutralRecordReader> Sample(
        StorageContainerReference reference,
        int take,
        CancellationToken ct = default)
    {
        if (take <= 0) throw new ArgumentOutOfRangeException(nameof(take));
        var value = Require(reference);
        var connection = await Open(ct).ConfigureAwait(false);
        var command = connection.CreateCommand();
        try
        {
            var table = Qualify(value.Address);
            var (sql, parameters) = Dialect.Select switch
            {
                SelectShape.Top => (
                    $"SELECT TOP ({Dialect.Parameter(0)}) * FROM {table}",
                    SqlParameters.Positional([take + 1])),
                SelectShape.Rows => (
                    $"SELECT * FROM {table} ROWS {take + 1}",
                    (SqlParameters?)null),
                _ => (
                    $"SELECT * FROM {table} LIMIT {Dialect.Parameter(0)}",
                    SqlParameters.Positional([take + 1]))
            };
            command.CommandText = parameters is null
                ? sql
                : parameters.Bind(command, sql, Dialect.ParameterPrefix(), Dialect.StripParameterSigil);
        }
        catch
        {
            await command.DisposeAsync().ConfigureAwait(false);
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return await RelationalNeutralReader.Open(connection, command, ct, take).ConfigureAwait(false);
    }

    protected abstract Task<DbConnection> Open(CancellationToken ct);

    protected abstract CatalogListingQuery CatalogQuery(int takePlusOne, int offset);

    protected virtual void ValidateReference(RelationalContainerReference reference)
    {
    }

    protected RelationalContainerReference ContainerReference(string? schema, string name, string kind) =>
        new(Source, schema is null ? StorageAddress.From(name) : StorageAddress.From(schema, name), kind);

    protected static async Task<DbConnection> OpenConnection(DbConnection connection, CancellationToken ct)
    {
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    protected RelationalContainerReference Require(StorageContainerReference reference)
    {
        if (reference is not RelationalContainerReference relational ||
            !string.Equals(relational.Source, Source, StringComparison.OrdinalIgnoreCase))
            throw new StorageReferenceSourceMismatchException(Source, reference.Source);
        ValidateReference(relational);
        return relational;
    }

    protected StorageContainerDescriptor Descriptor(
        string? schema,
        string name,
        string kind,
        IReadOnlyList<DataField>? shape)
    {
        var address = schema is null ? StorageAddress.From(name) : StorageAddress.From(schema, name);
        var displayPath = schema is null ? name : $"{schema}/{name}";
        var reference = new RelationalContainerReference(Source, address, kind);
        var view = kind.Contains("VIEW", StringComparison.OrdinalIgnoreCase);
        var writable = !view && SourceWritable;
        var traits = StorageContainerTraits.Records |
                     (view
                         ? StorageContainerTraits.Virtual | StorageContainerTraits.ReadOnly
                         : StorageContainerTraits.Physical) |
                     (writable ? StorageContainerTraits.None : StorageContainerTraits.ReadOnly);
        var operations = StorageContainerOperations.Describe | StorageContainerOperations.Sample |
                         StorageContainerOperations.Query |
                         (writable ? StorageContainerOperations.Write : StorageContainerOperations.None);
        return new StorageContainerDescriptor(reference, address, displayPath, kind, traits, operations, shape);
    }

    private string Qualify(StorageAddress address)
    {
        var table = Dialect.QuoteIdent(address.Name);
        if (address.Namespace.Count == 0) return table;
        var schema = Dialect.QuoteIdent(address.Namespace[^1]);
        return $"{schema}.{table}";
    }

    private int Continuation(string? value) => string.IsNullOrWhiteSpace(value)
        ? 0
        : int.TryParse(value, out var offset) && offset >= 0
            ? offset
            : throw new ArgumentException($"{Dialect.ProviderName} container continuation is invalid.", nameof(value));
}
