using System.Globalization;
using System.Runtime.InteropServices;
using Koan.Data.Abstractions;
using Koan.Data.Connector.Sqlite;
using Koan.Data.Relational;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Microsoft.Data.Sqlite;
using Schema = Koan.Data.Vector.Connector.SqliteVec.Infrastructure.Constants.Schema;

namespace Koan.Data.Vector.Connector.SqliteVec;

/// <summary>
/// One vec0 virtual table per variant over the SQLite adapter's connector: the composite <see cref="StorageId"/> is the
/// primary key, the scope identity is vec0's partition key, and a batch is written in one transaction.
/// </summary>
internal sealed class SqliteVecStore<TKey>(SqliteConnector connector, SqliteProvider dialect, RelationalRoute route) :
    IVectorStore<TKey>,
    IVectorSpaceShape
    where TKey : notnull
{
    // vec0 reports cosine distance (1 - c) and true L2 distance.
    public double ToCanonical(VectorMetric metric, double nativeScore) => metric switch
    {
        VectorMetric.Cosine => 1d - nativeScore,
        VectorMetric.Euclidean => nativeScore,
        _ => throw new NotSupportedException($"SqliteVec does not support metric '{metric}'.")
    };

    public async Task<NativeShape?> Describe(VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        if (route.Local is { IsInMemory: false } local && !File.Exists(local.Path)) return null;
        await using var connection = await Open(ConnectionUse.ReadOnly, ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = $name";
        command.Parameters.AddWithValue("$name", space.Container.Value);
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is string sql ? Shape(sql) : null;
    }

    public async Task Create(VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        if (route.Local is { IsInMemory: false } local) local.EnsureDirectory(isFile: true);
        await using var connection = await Open(ConnectionUse.Shared, ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText =
            $"CREATE VIRTUAL TABLE IF NOT EXISTS {Table(space)} USING vec0(" +
            $"{Schema.Id} TEXT PRIMARY KEY, " +
            $"{Schema.Embedding} float[{space.Plan.Dimensions}] distance_metric={MetricSql(space.Plan.Metric)}, " +
            $"{Schema.Scope} TEXT PARTITION KEY, +{Schema.Logical} TEXT, +{Schema.Metadata} TEXT)";
        _ = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public IReadOnlyList<ShapeMismatch> Compare(VectorSpace space, NativeShape found)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(found);
        var mismatches = new List<ShapeMismatch>();
        if (found.Dimensions != space.Plan.Dimensions)
            mismatches.Add(new ShapeMismatch("Dimensions",
                space.Plan.Dimensions.ToString(CultureInfo.InvariantCulture),
                found.Dimensions.ToString(CultureInfo.InvariantCulture)));
        if (found.Metric != space.Plan.Metric)
            mismatches.Add(new ShapeMismatch("Metric", space.Plan.Metric.ToString(), found.RawMetric ?? "absent"));
        if (found.Details is { } details)
        {
            foreach (var (column, state) in details)
            {
                if (state != "present")
                    mismatches.Add(new ShapeMismatch($"Column:{column}", "present", state));
            }
        }
        return mismatches;
    }

    public async Task<IReadOnlyList<WriteOutcome>?> Write(VectorWriteBatch batch, VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(space);
        var outcomes = new WriteOutcome[batch.Items.Count];
        if (outcomes.Length == 0) return outcomes;

        var table = Table(space);
        await using var connection = await Open(ConnectionUse.Shared, ct).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connector
            .BeginTransaction(connection, immediate: true, ct).ConfigureAwait(false);
        await using var remove = Command(connection, transaction, $"DELETE FROM {table} WHERE {Schema.Id} = $id");
        await using var insert = Command(connection, transaction,
            $"INSERT INTO {table}({Schema.Id}, {Schema.Embedding}, {Schema.Scope}, {Schema.Logical}, {Schema.Metadata}) " +
            "VALUES ($id, $embedding, $scope, $logical, $metadata)");
        var removeId = remove.Parameters.Add("$id", SqliteType.Text);
        var id = insert.Parameters.Add("$id", SqliteType.Text);
        var embedding = insert.Parameters.Add("$embedding", SqliteType.Blob);
        insert.Parameters.AddWithValue("$scope", space.ScopeIdentity);
        var logical = insert.Parameters.Add("$logical", SqliteType.Text);
        var metadata = insert.Parameters.Add("$metadata", SqliteType.Text);

        for (var index = 0; index < outcomes.Length; index++)
        {
            ct.ThrowIfCancellationRequested();
            var item = batch.Items[index];
            removeId.Value = item.Id.Value;
            var existed = await remove.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
            id.Value = item.Id.Value;
            embedding.Value = MemoryMarshal.AsBytes(item.Embedding.Span).ToArray();
            logical.Value = item.Id.LogicalKey;
            metadata.Value = (object?)VectorMetadata.ToJson(item.Metadata) ?? DBNull.Value;
            _ = await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            outcomes[index] = existed ? WriteOutcome.Updated : WriteOutcome.Inserted;
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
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

        await using var connection = await Open(ConnectionUse.Shared, ct).ConfigureAwait(false);
        await using var command = Command(connection, null,
            $"SELECT {Schema.Metadata}{(withEmbedding ? $", {Schema.Embedding}" : string.Empty)} " +
            $"FROM {Table(space)} WHERE {Schema.Id} = $id");
        var id = command.Parameters.Add("$id", SqliteType.Text);
        for (var index = 0; index < ids.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            id.Value = ids[index].Value;
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false)) continue;
            output[index] = new StoredVector(
                ids[index],
                withEmbedding ? Embedding(reader.GetFieldValue<byte[]>(1), space.Plan) : ReadOnlyMemory<float>.Empty,
                reader.IsDBNull(0) ? null : VectorMetadata.FromJson(reader.GetString(0)));
        }
        return output;
    }

    public async Task<IReadOnlyList<bool>> Remove(IReadOnlyList<StorageId> ids, VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(space);
        var removed = new bool[ids.Count];
        if (ids.Count == 0) return removed;

        await using var connection = await Open(ConnectionUse.Shared, ct).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connector
            .BeginTransaction(connection, immediate: true, ct).ConfigureAwait(false);
        await using var command = Command(connection, transaction, $"DELETE FROM {Table(space)} WHERE {Schema.Id} = $id");
        var id = command.Parameters.Add("$id", SqliteType.Text);
        for (var index = 0; index < ids.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            id.Value = ids[index].Value;
            removed[index] = await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
        }
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return removed;
    }

    public async Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(space);
        await using var connection = await Open(ConnectionUse.Shared, ct).ConfigureAwait(false);
        await using var command = Command(connection, null,
            $"SELECT {Schema.Id}, {Schema.Logical}, distance, {Schema.Metadata} FROM {Table(space)} " +
            $"WHERE {Schema.Embedding} MATCH $embedding AND k = $k AND {Schema.Scope} = $scope ORDER BY distance");
        command.Parameters.AddWithValue("$embedding", MemoryMarshal.AsBytes(request.Embedding.Span).ToArray());
        command.Parameters.AddWithValue("$k", request.Candidates);
        command.Parameters.AddWithValue("$scope", space.ScopeIdentity);

        var hits = new List<NativeHit>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            hits.Add(new NativeHit(
                new StorageId(reader.GetString(0), reader.GetString(1)),
                reader.GetDouble(2),
                reader.IsDBNull(3) ? null : VectorMetadata.FromJson(reader.GetString(3))));
        }
        return hits;
    }

    public async Task<long?> Clear(VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(space);
        await using var connection = await Open(ConnectionUse.Shared, ct).ConfigureAwait(false);
        await using var command = Command(connection, null, $"DELETE FROM {Table(space)} WHERE {Schema.Scope} = $scope");
        command.Parameters.AddWithValue("$scope", space.ScopeIdentity);
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async ValueTask<SqliteConnection> Open(ConnectionUse use, CancellationToken ct) =>
        (SqliteConnection)await connector.Open(route, use, ct).ConfigureAwait(false);

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction, string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private string Table(VectorSpace space) => dialect.Quote(space.Container).Quoted;

    private static string MetricSql(VectorMetric metric) => metric switch
    {
        VectorMetric.Cosine => "cosine",
        VectorMetric.Euclidean => "L2",
        _ => throw new NotSupportedException($"SqliteVec does not support metric '{metric}'.")
    };

    private static ReadOnlyMemory<float> Embedding(byte[] bytes, VectorSpacePlan plan)
    {
        if (bytes.Length != plan.Dimensions * sizeof(float))
            throw new InvalidOperationException(
                $"SqliteVec returned {bytes.Length} embedding bytes; space '{plan.Name}' requires {plan.Dimensions * sizeof(float)}.");
        return MemoryMarshal.Cast<byte, float>(bytes).ToArray();
    }

    // Reads dimensions, metric, and the required columns back from the vec0 declaration SQLite keeps in sqlite_master.
    private static NativeShape Shape(string sql)
    {
        var compact = new string(sql
            .Where(static character => !char.IsWhiteSpace(character) && character != '"')
            .Select(char.ToLowerInvariant)
            .ToArray());
        var dimensions = int.TryParse(Between(compact, $"{Schema.Embedding}float[", "]"),
            NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
        var rawMetric = Between(compact, "distance_metric=", ",") ?? "l2";
        VectorMetric? metric = rawMetric switch
        {
            "cosine" => VectorMetric.Cosine,
            "l2" => VectorMetric.Euclidean,
            _ => null
        };
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [Schema.Id] = State(compact, $"{Schema.Id}textprimarykey"),
            [Schema.Scope] = State(compact, $"{Schema.Scope}textpartitionkey"),
            [Schema.Logical] = State(compact, $"+{Schema.Logical}text"),
            [Schema.Metadata] = State(compact, $"+{Schema.Metadata}text")
        };
        return new NativeShape(dimensions, metric, rawMetric, details);

        static string State(string compact, string declaration) =>
            compact.Contains(declaration, StringComparison.Ordinal) ? "present" : "absent";

        static string? Between(string text, string start, string end)
        {
            var from = text.IndexOf(start, StringComparison.Ordinal);
            if (from < 0) return null;
            from += start.Length;
            var to = text.IndexOf(end, from, StringComparison.Ordinal);
            return to < 0 ? null : text[from..to];
        }
    }
}
