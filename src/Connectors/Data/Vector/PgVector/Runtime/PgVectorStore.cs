using System.Buffers;
using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Relational;
using Koan.Data.Relational.Npgsql;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Npgsql;
using NpgsqlTypes;

namespace Koan.Data.Vector.Connector.PgVector;

internal sealed class PgVectorStore<TKey>(
    NpgsqlConnector connector,
    Func<RelationalRoute> getRoute,
    PgVectorOptions options) :
    IVectorStore<TKey>,
    IVectorSpaceShape,
    IFilteredNearest<PgVectorSqlFilter>
    where TKey : notnull
{
    public double ToCanonical(VectorMetric metric, double nativeScore) => metric switch
    {
        VectorMetric.Cosine => 1d - nativeScore,
        VectorMetric.Euclidean => nativeScore,
        VectorMetric.DotProduct => -nativeScore,
        _ => throw new NotSupportedException($"PgVector does not support metric '{metric}'.")
    };

    public FilterSupport Support => PgVectorFilterSpelling.Instance.Support;
    public PgVectorSqlFilter And(IReadOnlyList<PgVectorSqlFilter> operands) => PgVectorFilterSpelling.Instance.And(operands);
    public PgVectorSqlFilter Or(IReadOnlyList<PgVectorSqlFilter> operands) => PgVectorFilterSpelling.Instance.Or(operands);
    public PgVectorSqlFilter Not(PgVectorSqlFilter operand) => PgVectorFilterSpelling.Instance.Not(operand);
    public PgVectorSqlFilter Eq(FilterField field, object? value, bool ignoreCase) => PgVectorFilterSpelling.Instance.Eq(field, value, ignoreCase);
    public PgVectorSqlFilter Ne(FilterField field, object? value, bool ignoreCase) => PgVectorFilterSpelling.Instance.Ne(field, value, ignoreCase);
    public PgVectorSqlFilter Gt(FilterField field, object? value) => PgVectorFilterSpelling.Instance.Gt(field, value);
    public PgVectorSqlFilter Gte(FilterField field, object? value) => PgVectorFilterSpelling.Instance.Gte(field, value);
    public PgVectorSqlFilter Lt(FilterField field, object? value) => PgVectorFilterSpelling.Instance.Lt(field, value);
    public PgVectorSqlFilter Lte(FilterField field, object? value) => PgVectorFilterSpelling.Instance.Lte(field, value);
    public PgVectorSqlFilter In(FilterField field, IReadOnlyList<object> values, bool ignoreCase) => PgVectorFilterSpelling.Instance.In(field, values, ignoreCase);
    public PgVectorSqlFilter Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase) => PgVectorFilterSpelling.Instance.Nin(field, values, ignoreCase);
    public PgVectorSqlFilter Has(FilterField field, object? value, bool ignoreCase) => PgVectorFilterSpelling.Instance.Has(field, value, ignoreCase);
    public PgVectorSqlFilter HasAny(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => PgVectorFilterSpelling.Instance.HasAny(field, values, ignoreCase);
    public PgVectorSqlFilter HasAll(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => PgVectorFilterSpelling.Instance.HasAll(field, values, ignoreCase);
    public PgVectorSqlFilter HasNone(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) => PgVectorFilterSpelling.Instance.HasNone(field, values, ignoreCase);
    public PgVectorSqlFilter Size(FilterField field, int size) => PgVectorFilterSpelling.Instance.Size(field, size);
    public PgVectorSqlFilter Exists(FilterField field, bool exists) => PgVectorFilterSpelling.Instance.Exists(field, exists);

    public async Task<NativeShape?> Describe(VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        await using var connection = await OpenConnection(ConnectionUse.ReadOnly, ct).ConfigureAwait(false);
        return await InspectShape(connection, null, space.Container.Value, ct).ConfigureAwait(false);
    }

    public async Task Create(VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        var table = space.Container.Value;
        await using var connection = await OpenConnection(ConnectionUse.Shared, ct).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        // Extension creation is database-wide; serialize on advisory locks so concurrent table creators
        // cannot race PostgreSQL's non-atomic CREATE EXTENSION IF NOT EXISTS path.
        await AdvisoryLock(connection, transaction, "extension", ct).ConfigureAwait(false);
        await AdvisoryLock(connection, transaction, $"table:{table}", ct).ConfigureAwait(false);

        if (await InspectShape(connection, transaction, table, ct).ConfigureAwait(false) is null)
        {
            await EnsureExtension(connection, transaction, table, ct).ConfigureAwait(false);
            await CreateTable(connection, transaction, space, ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    public IReadOnlyList<ShapeMismatch> Compare(VectorSpace space, NativeShape found)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(found);
        var mismatches = new List<ShapeMismatch>();
        var details = found.Details;

        if (found.Dimensions != space.Plan.Dimensions)
        {
            mismatches.Add(new ShapeMismatch(
                "Dimensions",
                space.Plan.Dimensions.ToString(CultureInfo.InvariantCulture),
                found.Dimensions > 0
                    ? found.Dimensions.ToString(CultureInfo.InvariantCulture)
                    : found.RawMetric ?? "invalid"));
        }

        if (found.Metric != space.Plan.Metric)
        {
            mismatches.Add(new ShapeMismatch(
                "Metric",
                space.Plan.Metric.ToString(),
                found.Metric?.ToString() ?? found.RawMetric ?? "absent"));
        }

        if (details is not null)
        {
            CheckDetail(details, "col_id", "text|NOT NULL", "Column:id", mismatches);
            CheckDetail(details, "col_scope", "text|NOT NULL", "Column:scope", mismatches);
            CheckDetail(details, "col_embedding_notnull", "NOT NULL", "Column:embedding", mismatches);
            CheckDetail(details, "col_metadata", "json|NULL", "Column:metadata", mismatches);
            CheckDetail(details, "col_filter_data", "jsonb|NULL", "Column:filter_data", mismatches);
            CheckDetail(details, "pk", "scope,id|nondeferrable", "PrimaryKey", mismatches);

            if (details.TryGetValue("extra_required", out var extra) && !string.IsNullOrWhiteSpace(extra))
                mismatches.Add(new ShapeMismatch("ExtraRequiredColumns", "none", extra));

            if (details.TryGetValue("marker", out var markerState) && markerState != "valid")
                mismatches.Add(new ShapeMismatch("ShapeMarker", "valid", markerState));

            if (details.TryGetValue("space", out var actualSpace) &&
                !string.Equals(actualSpace, space.Plan.Name, StringComparison.Ordinal))
            {
                mismatches.Add(new ShapeMismatch("Space", space.Plan.Name, actualSpace));
            }

            if (details.TryGetValue("model", out var actualModel))
            {
                var expectedModel = space.Plan.Model ?? string.Empty;
                if (!string.Equals(actualModel, expectedModel, StringComparison.Ordinal))
                    mismatches.Add(new ShapeMismatch("Model", space.Plan.Model ?? "<none>", actualModel.Length == 0 ? "<none>" : actualModel));
            }
        }

        return mismatches;
    }

    public async Task<IReadOnlyList<WriteOutcome>?> Write(
        VectorWriteBatch batch,
        VectorSpace space,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(space);
        if (batch.Items.Count == 0) return Array.Empty<WriteOutcome>();

        var items = batch.Items;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var prepared = new (string Id, string Embedding, string? Metadata, string? FilterData)[items.Count];

        for (var i = 0; i < items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = items[i];
            if (!seen.Add(item.Id.Value))
            {
                throw new ArgumentException(
                    $"PgVector batch write contains duplicate identity '{item.Id.Value}'. Submit each identity once.",
                    nameof(batch));
            }

            var metadata = VectorMetadata.ToJson(item.Metadata);
            var filterData = PgVectorFilterSpelling.ToIndexJson(item.Metadata);
            var metadataBytes = metadata is null ? 0 : Encoding.UTF8.GetByteCount(metadata);
            var filterBytes = filterData is null ? 0 : Encoding.UTF8.GetByteCount(filterData);
            if (metadataBytes > options.MaxMetadataBytesPerPoint || filterBytes > options.MaxMetadataBytesPerPoint)
            {
                throw new InvalidOperationException(
                    $"PgVector point metadata exceeds the configured {options.MaxMetadataBytesPerPoint} byte limit.");
            }

            prepared[i] = (item.Id.Value, ToVectorLiteral(item.Embedding.Span), metadata, filterData);
        }

        var table = NpgsqlConnector.Quote(space.Container.Value);
        var idCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.Id);
        var scopeCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.Scope);
        var embCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.Embedding);
        var metaCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.Metadata);
        var filterCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.FilterData);

        await using var connection = await OpenConnection(ConnectionUse.Shared, ct).ConfigureAwait(false);
        await using var command = Command(connection, string.Empty);
        command.Parameters.AddWithValue("scope", space.ScopeIdentity);

        var values = new StringBuilder();
        for (var i = 0; i < prepared.Length; i++)
        {
            if (i > 0) values.Append(',');
            values.Append($"({i}, @id{i}, CAST(@emb{i} AS vector), CAST(@meta{i} AS json), CAST(@flt{i} AS jsonb))");
            command.Parameters.AddWithValue($"id{i}", prepared[i].Id);
            command.Parameters.AddWithValue($"emb{i}", prepared[i].Embedding);
            command.Parameters.Add($"meta{i}", NpgsqlDbType.Text).Value = (object?)prepared[i].Metadata ?? DBNull.Value;
            command.Parameters.Add($"flt{i}", NpgsqlDbType.Text).Value = (object?)prepared[i].FilterData ?? DBNull.Value;
        }

        command.CommandText =
            $"WITH input(ordinal, id, embedding, metadata, filter_data) AS (VALUES {values}), " +
            $"prior AS MATERIALIZED (SELECT input.ordinal FROM input JOIN {table} AS stored " +
            $"ON stored.{scopeCol} = @scope AND stored.{idCol} = input.id), " +
            $"mutation AS (INSERT INTO {table} ({idCol}, {scopeCol}, {embCol}, {metaCol}, {filterCol}) " +
            "SELECT input.id, @scope, input.embedding, input.metadata, input.filter_data FROM input ORDER BY input.ordinal " +
            $"ON CONFLICT ({scopeCol}, {idCol}) DO UPDATE SET " +
            $"{embCol} = EXCLUDED.{embCol}, {metaCol} = EXCLUDED.{metaCol}, {filterCol} = EXCLUDED.{filterCol} " +
            $"RETURNING {idCol}) " +
            "SELECT input.ordinal, prior.ordinal IS NOT NULL, (SELECT count(*) FROM mutation) " +
            "FROM input LEFT JOIN prior USING (ordinal) ORDER BY input.ordinal";

        var outcomes = new WriteOutcome[prepared.Length];
        var rows = 0;
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var index = reader.GetInt32(0);
            if (index < 0 || index >= prepared.Length || reader.GetInt64(2) != prepared.Length)
                throw new InvalidOperationException("PgVector did not confirm the awaited batch mutation.");
            outcomes[index] = reader.GetBoolean(1) ? WriteOutcome.Updated : WriteOutcome.Inserted;
            rows++;
        }

        if (rows != prepared.Length)
            throw new InvalidOperationException("PgVector did not return every awaited batch mutation outcome.");
        return outcomes;
    }

    public async Task<IReadOnlyList<StoredVector?>> Read(
        IReadOnlyList<StorageId> ids,
        VectorSpace space,
        bool withEmbedding,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(space);
        var output = new StoredVector?[ids.Count];
        if (ids.Count == 0) return output;

        var keys = new string[ids.Count];
        for (var i = 0; i < ids.Count; i++) keys[i] = ids[i].Value;

        var table = NpgsqlConnector.Quote(space.Container.Value);
        var idCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.Id);
        var scopeCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.Scope);
        var embCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.Embedding);
        var metaCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.Metadata);

        await using var connection = await OpenConnection(ConnectionUse.Shared, ct).ConfigureAwait(false);
        await using var command = Command(
            connection,
            withEmbedding
                ? $"SELECT {idCol}, {embCol}::text, {metaCol}::text FROM {table} WHERE {scopeCol} = @scope AND {idCol} = ANY(@ids)"
                : $"SELECT {idCol}, {metaCol}::text FROM {table} WHERE {scopeCol} = @scope AND {idCol} = ANY(@ids)");
        command.Parameters.AddWithValue("scope", space.ScopeIdentity);
        command.Parameters.AddWithValue("ids", keys);

        var byId = new Dictionary<string, (ReadOnlyMemory<float> Embedding, DataObject? Metadata)>(StringComparer.Ordinal);
        try
        {
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var id = reader.GetString(0);
                var embedding = withEmbedding ? ParseVector(reader.GetString(1), space.Plan) : ReadOnlyMemory<float>.Empty;
                var metaOrdinal = withEmbedding ? 2 : 1;
                var metadata = reader.IsDBNull(metaOrdinal) ? null : VectorMetadata.FromJson(reader.GetString(metaOrdinal));
                byId[id] = (embedding, metadata);
            }
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            return output;
        }

        for (var i = 0; i < ids.Count; i++)
        {
            if (byId.TryGetValue(ids[i].Value, out var entry))
                output[i] = new StoredVector(ids[i], entry.Embedding, VectorMetadata.Clone(entry.Metadata));
        }

        return output;
    }

    public async Task<IReadOnlyList<bool>> Remove(
        IReadOnlyList<StorageId> ids,
        VectorSpace space,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(space);
        var removed = new bool[ids.Count];
        if (ids.Count == 0) return removed;

        var keys = new string[ids.Count];
        for (var i = 0; i < ids.Count; i++) keys[i] = ids[i].Value;

        var table = NpgsqlConnector.Quote(space.Container.Value);
        var idCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.Id);
        var scopeCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.Scope);

        await using var connection = await OpenConnection(ConnectionUse.Shared, ct).ConfigureAwait(false);
        await using var command = Command(
            connection,
            $"DELETE FROM {table} WHERE {scopeCol} = @scope AND {idCol} = ANY(@ids) RETURNING {idCol}");
        command.Parameters.AddWithValue("scope", space.ScopeIdentity);
        command.Parameters.AddWithValue("ids", keys);

        var deleted = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                deleted.Add(reader.GetString(0));
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            return removed;
        }

        for (var i = 0; i < ids.Count; i++)
            removed[i] = deleted.Contains(ids[i].Value);
        return removed;
    }

    public Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, VectorSpace space, CancellationToken ct) =>
        NearestCore(request, null, space, ct);

    public Task<IReadOnlyList<NativeHit>> Nearest(
        NearestRequest request,
        PgVectorSqlFilter filter,
        VectorSpace space,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return NearestCore(request, filter, space, ct);
    }

    public Task<long?> Clear(VectorSpace space, CancellationToken ct) =>
        ClearCore(space, null, ct);

    public Task<long?> Clear(VectorSpace space, PgVectorSqlFilter scope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return ClearCore(space, scope, ct);
    }

    private async Task<IReadOnlyList<NativeHit>> NearestCore(
        NearestRequest request,
        PgVectorSqlFilter? filter,
        VectorSpace space,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(space);

        var table = NpgsqlConnector.Quote(space.Container.Value);
        var idCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.Id);
        var scopeCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.Scope);
        var embCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.Embedding);
        var metaCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.Metadata);
        var filterCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.FilterData);

        await using var connection = await OpenConnection(ConnectionUse.Shared, ct).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);

        try
        {
            await using (var exact = Command(
                             connection,
                             "SET LOCAL enable_seqscan = on; SET LOCAL enable_indexscan = off; " +
                             "SET LOCAL enable_indexonlyscan = off; SET LOCAL enable_bitmapscan = off",
                             transaction))
            {
                _ = await exact.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            var hits = new List<NativeHit>(Math.Min(request.Candidates, options.MaxSearchCandidates));
            await using (var command = Command(connection, string.Empty, transaction))
            {
                command.Parameters.AddWithValue("query", ToVectorLiteral(request.Embedding.Span));
                command.Parameters.AddWithValue("scope", space.ScopeIdentity);
                command.Parameters.AddWithValue("limit", request.Candidates);
                var whereFilter = filter is null
                    ? string.Empty
                    : $" AND ({filter.Emit(new PgVectorSqlBindContext(command, filterCol))})";
                var distance = $"{embCol} {DistanceOperator(space.Plan.Metric)} CAST(@query AS vector)";
                command.CommandText =
                    $"SELECT {idCol}, {metaCol}::text, {distance} AS distance " +
                    $"FROM {table} " +
                    $"WHERE {scopeCol} = @scope{whereFilter} " +
                    $"ORDER BY distance, {idCol} COLLATE \"C\" LIMIT @limit";

                await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    var rawDistance = reader.GetDouble(2);
                    if (!double.IsFinite(rawDistance))
                        throw new InvalidOperationException("PgVector returned a non-finite vector distance.");
                    var storedId = reader.GetString(0);
                    var metadata = reader.IsDBNull(1) ? null : VectorMetadata.FromJson(reader.GetString(1));
                    hits.Add(new NativeHit(
                        new StorageId(storedId, ExtractLogicalKey(storedId)),
                        rawDistance,
                        metadata));
                }
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return hits;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            return Array.Empty<NativeHit>();
        }
    }

    private async Task<long?> ClearCore(VectorSpace space, PgVectorSqlFilter? scope, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        var table = NpgsqlConnector.Quote(space.Container.Value);
        var scopeCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.Scope);
        var filterCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.FilterData);

        await using var connection = await OpenConnection(ConnectionUse.Shared, ct).ConfigureAwait(false);
        await using var command = Command(connection, string.Empty);
        command.Parameters.AddWithValue("scope", space.ScopeIdentity);
        var whereFilter = scope is null
            ? string.Empty
            : $" AND ({scope.Emit(new PgVectorSqlBindContext(command, filterCol))})";
        command.CommandText = $"DELETE FROM {table} WHERE {scopeCol} = @scope{whereFilter}";
        try
        {
            return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            return 0L;
        }
    }

    private async Task<NativeShape?> InspectShape(
        NpgsqlConnection connection,
        NpgsqlTransaction? transaction,
        string table,
        CancellationToken ct)
    {
        await using var command = Command(connection, """
            SELECT
              (SELECT format_type(column_info.atttypid, column_info.atttypmod)
                 FROM pg_attribute AS column_info
                WHERE column_info.attrelid = relation.oid
                  AND column_info.attname = @embedding
                  AND NOT column_info.attisdropped),
              obj_description(relation.oid, 'pg_class'),
              (SELECT format_type(column_info.atttypid, column_info.atttypmod)
                 FROM pg_attribute AS column_info
                WHERE column_info.attrelid = relation.oid
                  AND column_info.attname = @id
                  AND NOT column_info.attisdropped),
              (SELECT format_type(column_info.atttypid, column_info.atttypmod)
                 FROM pg_attribute AS column_info
                WHERE column_info.attrelid = relation.oid
                  AND column_info.attname = @scope
                  AND NOT column_info.attisdropped),
              (SELECT format_type(column_info.atttypid, column_info.atttypmod)
                 FROM pg_attribute AS column_info
                WHERE column_info.attrelid = relation.oid
                  AND column_info.attname = @metadata
                  AND NOT column_info.attisdropped),
              (SELECT format_type(column_info.atttypid, column_info.atttypmod)
                 FROM pg_attribute AS column_info
                WHERE column_info.attrelid = relation.oid
                  AND column_info.attname = @filter_data
                  AND NOT column_info.attisdropped),
              (SELECT string_agg(key_column.attname::text, ',' ORDER BY key_part.ordinality)
                 FROM pg_constraint AS key_constraint
                 CROSS JOIN LATERAL unnest(key_constraint.conkey)
                    WITH ORDINALITY AS key_part(attnum, ordinality)
                 JOIN pg_attribute AS key_column
                   ON key_column.attrelid = key_constraint.conrelid
                  AND key_column.attnum = key_part.attnum
                WHERE key_constraint.conrelid = relation.oid
                  AND key_constraint.contype = 'p'),
              (SELECT column_info.attnotnull
                 FROM pg_attribute AS column_info
                WHERE column_info.attrelid = relation.oid
                  AND column_info.attname = @embedding
                  AND NOT column_info.attisdropped),
              (SELECT column_info.attnotnull
                 FROM pg_attribute AS column_info
                WHERE column_info.attrelid = relation.oid
                  AND column_info.attname = @id
                  AND NOT column_info.attisdropped),
              (SELECT column_info.attnotnull
                 FROM pg_attribute AS column_info
                WHERE column_info.attrelid = relation.oid
                  AND column_info.attname = @scope
                  AND NOT column_info.attisdropped),
              (SELECT column_info.attnotnull
                 FROM pg_attribute AS column_info
                WHERE column_info.attrelid = relation.oid
                  AND column_info.attname = @metadata
                  AND NOT column_info.attisdropped),
              (SELECT column_info.attnotnull
                 FROM pg_attribute AS column_info
                WHERE column_info.attrelid = relation.oid
                  AND column_info.attname = @filter_data
                  AND NOT column_info.attisdropped),
              (SELECT key_constraint.condeferrable
                 FROM pg_constraint AS key_constraint
                WHERE key_constraint.conrelid = relation.oid
                  AND key_constraint.contype = 'p'),
              (SELECT string_agg(column_info.attname::text, ',' ORDER BY column_info.attnum)
                 FROM pg_attribute AS column_info
                WHERE column_info.attrelid = relation.oid
                  AND column_info.attnum > 0
                  AND NOT column_info.attisdropped
                  AND column_info.attnotnull
                  AND NOT column_info.atthasdef
                  AND column_info.attgenerated = ''
                  AND column_info.attidentity = ''
                  AND column_info.attname::text NOT IN (@embedding, @id, @scope, @metadata, @filter_data))
            FROM pg_class AS relation
            JOIN pg_namespace AS namespace ON namespace.oid = relation.relnamespace
            WHERE namespace.nspname = current_schema()
              AND relation.relname = @table
              AND relation.relkind IN ('r', 'p')
            """, transaction);
        command.Parameters.AddWithValue("embedding", Infrastructure.Constants.Schema.Embedding);
        command.Parameters.AddWithValue("id", Infrastructure.Constants.Schema.Id);
        command.Parameters.AddWithValue("scope", Infrastructure.Constants.Schema.Scope);
        command.Parameters.AddWithValue("metadata", Infrastructure.Constants.Schema.Metadata);
        command.Parameters.AddWithValue("filter_data", Infrastructure.Constants.Schema.FilterData);
        command.Parameters.AddWithValue("table", table);

        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false)) return null;

        var embeddingType = reader.IsDBNull(0) ? null : reader.GetString(0);
        var comment = reader.IsDBNull(1) ? null : reader.GetString(1);
        var idType = reader.IsDBNull(2) ? null : reader.GetString(2);
        var scopeType = reader.IsDBNull(3) ? null : reader.GetString(3);
        var metadataType = reader.IsDBNull(4) ? null : reader.GetString(4);
        var filterDataType = reader.IsDBNull(5) ? null : reader.GetString(5);
        var primaryKey = reader.IsDBNull(6) ? null : reader.GetString(6);
        var embeddingNotNull = reader.IsDBNull(7) ? (bool?)null : reader.GetBoolean(7);
        var idNotNull = reader.IsDBNull(8) ? (bool?)null : reader.GetBoolean(8);
        var scopeNotNull = reader.IsDBNull(9) ? (bool?)null : reader.GetBoolean(9);
        var metadataNotNull = reader.IsDBNull(10) ? (bool?)null : reader.GetBoolean(10);
        var filterDataNotNull = reader.IsDBNull(11) ? (bool?)null : reader.GetBoolean(11);
        var primaryKeyDeferrable = reader.IsDBNull(12) ? (bool?)null : reader.GetBoolean(12);
        var extraRequired = reader.IsDBNull(13) ? null : reader.GetString(13);

        var dimensions = 0;
        if (embeddingType is not null &&
            embeddingType.StartsWith("vector(", StringComparison.Ordinal) &&
            embeddingType.EndsWith(')') &&
            int.TryParse(embeddingType.AsSpan(7, embeddingType.Length - 8), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedDims))
        {
            dimensions = parsedDims;
        }

        VectorMetric? metric = null;
        string? rawMetric = embeddingType;
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["col_id"] = $"{idType ?? "missing"}|{(idNotNull == true ? "NOT NULL" : "NULL")}",
            ["col_scope"] = $"{scopeType ?? "missing"}|{(scopeNotNull == true ? "NOT NULL" : "NULL")}",
            ["col_embedding_notnull"] = embeddingNotNull == true ? "NOT NULL" : "NULL",
            ["col_metadata"] = $"{metadataType ?? "missing"}|{(metadataNotNull == true ? "NOT NULL" : "NULL")}",
            ["col_filter_data"] = $"{filterDataType ?? "missing"}|{(filterDataNotNull == true ? "NOT NULL" : "NULL")}",
            ["pk"] = $"{primaryKey ?? "missing"}|{(primaryKeyDeferrable == false ? "nondeferrable" : "deferrable")}"
        };

        if (!string.IsNullOrWhiteSpace(extraRequired))
            details["extra_required"] = extraRequired;

        if (comment is not null && TryReadMarker(comment, out var spaceName, out var metricText, out var modelName))
        {
            details["marker"] = "valid";
            details["space"] = spaceName;
            details["model"] = modelName ?? string.Empty;
            rawMetric = metricText;
            if (Enum.TryParse<VectorMetric>(metricText, ignoreCase: false, out var parsedMetric))
                metric = parsedMetric;
        }
        else
        {
            details["marker"] = comment is null ? "absent" : "malformed";
        }

        return new NativeShape(dimensions, metric, rawMetric, details);
    }

    private async Task AdvisoryLock(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string name,
        CancellationToken ct)
    {
        await using var command = Command(
            connection,
            "SELECT pg_advisory_xact_lock(hashtextextended(@name, 0))",
            transaction);
        command.Parameters.AddWithValue("name", $"koan:pgvector:{name}");
        _ = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
    }

    private async Task EnsureExtension(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        string table,
        CancellationToken ct)
    {
        try
        {
            await using var command = Command(
                connection,
                $"CREATE EXTENSION IF NOT EXISTS {Infrastructure.Constants.Schema.Extension}",
                transaction);
            _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        catch (PostgresException error) when (error.SqlState == "42501")
        {
            throw new InvalidOperationException(
                $"PgVector cannot enable the PostgreSQL vector extension for table '{table}' with the configured role. Ask an administrator to run CREATE EXTENSION IF NOT EXISTS vector.",
                error);
        }
    }

    private async Task CreateTable(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        VectorSpace space,
        CancellationToken ct)
    {
        var table = NpgsqlConnector.Quote(space.Container.Value);
        var idCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.Id);
        var scopeCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.Scope);
        var embCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.Embedding);
        var metaCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.Metadata);
        var filterCol = NpgsqlConnector.Quote(Infrastructure.Constants.Schema.FilterData);

        await using (var create = Command(
                         connection,
                         $"CREATE TABLE IF NOT EXISTS {table} (" +
                         $"{idCol} text NOT NULL, " +
                         $"{scopeCol} text NOT NULL, " +
                         $"{embCol} vector({space.Plan.Dimensions}) NOT NULL, " +
                         $"{metaCol} json NULL, " +
                         $"{filterCol} jsonb NULL, " +
                         $"PRIMARY KEY ({scopeCol}, {idCol}))",
                         transaction))
        {
            _ = await create.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        var marker = BuildShapeMarker(space.Plan);
        await using var comment = Command(connection, $"COMMENT ON TABLE {table} IS '{marker}'", transaction);
        _ = await comment.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async ValueTask<NpgsqlConnection> OpenConnection(ConnectionUse use, CancellationToken ct)
    {
        var route = getRoute();
        DbConnection db = await connector.Open(route, use, ct).ConfigureAwait(false);
        return (NpgsqlConnection)db;
    }

    private NpgsqlCommand Command(
        NpgsqlConnection connection,
        string sql,
        NpgsqlTransaction? transaction = null)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = options.CommandTimeoutSeconds;
        command.Transaction = transaction;
        return command;
    }

    private static void CheckDetail(
        IReadOnlyDictionary<string, string> details,
        string key,
        string expected,
        string property,
        List<ShapeMismatch> mismatches)
    {
        if (details.TryGetValue(key, out var actual) && !string.Equals(actual, expected, StringComparison.Ordinal))
            mismatches.Add(new ShapeMismatch(property, expected, actual));
    }

    private static string DistanceOperator(VectorMetric metric) => metric switch
    {
        VectorMetric.Cosine => "<=>",
        VectorMetric.Euclidean => "<->",
        VectorMetric.DotProduct => "<#>",
        _ => throw new NotSupportedException($"PgVector does not support metric '{metric}'.")
    };

    private static string BuildShapeMarker(VectorSpacePlan plan)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("Space", plan.Name);
            writer.WriteString("Metric", plan.Metric.ToString());
            if (plan.Model is not null) writer.WriteString("Model", plan.Model);
            else writer.WriteNull("Model");
            writer.WriteEndObject();
        }
        return Infrastructure.Constants.Schema.ShapeMarkerPrefix + Convert.ToBase64String(buffer.WrittenSpan);
    }

    private static bool TryReadMarker(
        string comment,
        out string space,
        out string metric,
        out string? model)
    {
        space = string.Empty;
        metric = string.Empty;
        model = null;
        if (!comment.StartsWith(Infrastructure.Constants.Schema.ShapeMarkerPrefix, StringComparison.Ordinal))
            return false;

        try
        {
            var encoded = comment[Infrastructure.Constants.Schema.ShapeMarkerPrefix.Length..];
            using var document = JsonDocument.Parse(Convert.FromBase64String(encoded));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("Space", out var spaceEl) || spaceEl.ValueKind != JsonValueKind.String) return false;
            if (!root.TryGetProperty("Metric", out var metricEl) || metricEl.ValueKind != JsonValueKind.String) return false;
            space = spaceEl.GetString()!;
            metric = metricEl.GetString()!;
            if (root.TryGetProperty("Model", out var modelEl) && modelEl.ValueKind == JsonValueKind.String)
                model = modelEl.GetString();
            return true;
        }
        catch (Exception error) when (error is FormatException or JsonException)
        {
            return false;
        }
    }

    private static string ToVectorLiteral(ReadOnlySpan<float> embedding)
    {
        var builder = new StringBuilder(embedding.Length * 12 + 2).Append('[');
        for (var i = 0; i < embedding.Length; i++)
        {
            if (i > 0) builder.Append(',');
            builder.Append(embedding[i].ToString("R", CultureInfo.InvariantCulture));
        }
        return builder.Append(']').ToString();
    }

    private static ReadOnlyMemory<float> ParseVector(string value, VectorSpacePlan plan)
    {
        if (value.Length < 2 || value[0] != '[' || value[^1] != ']')
            throw new InvalidOperationException("PgVector returned an invalid vector representation.");
        var parts = value[1..^1].Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != plan.Dimensions)
            throw new InvalidOperationException(
                $"PgVector returned {parts.Length} dimensions; space '{plan.Name}' requires {plan.Dimensions}.");
        var result = new float[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out result[i]) ||
                !float.IsFinite(result[i]))
            {
                throw new InvalidOperationException("PgVector returned a non-finite or malformed vector value.");
            }
        }
        return result;
    }

    private static string ExtractLogicalKey(string storedId)
    {
        // StorageIdForm.Any format: "{container}\u001f{plan}\u001f{scope}\u001f{logical}".
        var first = storedId.IndexOf('\u001f');
        if (first < 0) return storedId;
        var second = storedId.IndexOf('\u001f', first + 1);
        if (second < 0) return storedId;
        var third = storedId.IndexOf('\u001f', second + 1);
        return third >= 0 ? storedId[(third + 1)..] : storedId;
    }
}
