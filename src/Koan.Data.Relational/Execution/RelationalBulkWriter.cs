using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Mapping;

namespace Koan.Data.Relational.Execution;

/// <summary>
/// Batched bulk upsert dispatcher computing chunk size from <see cref="StoreProfile.MaxParameters"/> and
/// per-row column/guard parameter counts (Rel §5). Handles multi-row <c>VALUES</c> batching, batched
/// <c>RETURNING</c> when generated keys or managed guards need per-row receipts, and foreign-table write routing.
/// </summary>
internal static class RelationalBulkWriter
{
    private const int DefaultBatchCap = 4_096;
    private const int FallbackMaxParameters = 32_766;
    private const int ParameterHeadroom = 1_000;

    internal static async Task WriteMany<TEntity, TKey>(
        RelationalStore<TEntity, TKey> store,
        RelationalSession session,
        RelationalRoutePlan<TEntity, TKey> route,
        IReadOnlyList<(RecordKey<TKey> Key, StoredRecord<TEntity> Record)> records,
        CancellationToken ct)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        if (records.Count == 0) return;

        // Validate every foreign route before opening a transaction so W1/W3/W6 leave zero partial writes (DATA-0183).
        var foreignRouted = route.Bound.Columns is { } columns && (columns.KeyGenerated || columns.InsertsRefused);
        if (route.Bound.Columns is not null)
        {
            foreach (var (_, record) in records)
                _ = route.Bound.RouteOf(record.Entity);
        }

        await using var tx = await store.BeginOperationTransaction(session, immediate: false, ct).ConfigureAwait(false);
        var work = session.WithTransaction(tx.Transaction);

        if (foreignRouted)
        {
            foreach (var (_, record) in records)
                await RelationalGuardedWrite.SaveOne(store, work, route, record, ct).ConfigureAwait(false);
            await tx.Commit(ct).ConfigureAwait(false);
            return;
        }

        var dialect = route.BindingPlan.Dialect;
        var canBatchMultiRow = route.StandardWrite.BulkPrefixSql is not null &&
                               route.StandardWrite.BulkSuffixSql is not null &&
                               dialect.Upsert is UpsertShape.OnConflict or UpsertShape.OnDuplicateKey;

        if (!canBatchMultiRow)
        {
            foreach (var (_, record) in records)
                await RelationalGuardedWrite.Upsert(store, work, route, record, ct).ConfigureAwait(false);
            await tx.Commit(ct).ConfigureAwait(false);
            return;
        }

        var managedCount = records[0].Record.Managed?.Count ?? 0;
        var colsPerRow = Math.Max(1, route.StandardWrite.Columns.Count + managedCount);
        var maxParams = dialect.Store.MaxParameters ?? FallbackMaxParameters;
        var budget = Math.Max(1, maxParams > ParameterHeadroom * 2 ? maxParams - ParameterHeadroom : maxParams / 2);
        var chunkSize = Math.Max(1, Math.Min(DefaultBatchCap, budget / colsPerRow));

        for (var offset = 0; offset < records.Count; offset += chunkSize)
        {
            var count = Math.Min(chunkSize, records.Count - offset);
            await DispatchChunk(store, work, route, records, offset, count, maxParams, ct).ConfigureAwait(false);
        }

        await tx.Commit(ct).ConfigureAwait(false);
    }

    private static async Task DispatchChunk<TEntity, TKey>(
        RelationalStore<TEntity, TKey> store,
        RelationalSession session,
        RelationalRoutePlan<TEntity, TKey> route,
        IReadOnlyList<(RecordKey<TKey> Key, StoredRecord<TEntity> Record)> records,
        int offset,
        int count,
        int maxParams,
        CancellationToken ct)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var dialect = route.BindingPlan.Dialect;
        var jsonPaths = route.BindingPlan.JsonPaths;
        var prefix = dialect.ParameterPrefix();

        var isGenerated = new bool[count];
        var anyGenerated = false;
        for (var local = 0; local < count; local++)
        {
            var rec = records[offset + local].Record;
            if (route.Mapping.Identity.IsGenerated &&
                RelationalGuardedWrite.IsDefaultKey<TEntity, TKey>(rec.Entity))
            {
                isGenerated[local] = true;
                anyGenerated = true;
            }
        }

        if (!anyGenerated)
        {
            var parameters = new SqlParameters();
            var rowTuples = new string[count];
            for (var local = 0; local < count; local++)
            {
                var rec = records[offset + local].Record;
                var cmd = route.Bound.Commands.Update(rec.Entity);
                RelationalGuardedWrite.BindWriteValues(
                    route.Bound, cmd, route.StandardWrite.Columns, rec.Managed, parameters, prefix: $"bulk_{local}_");
                rowTuples[local] = route.StandardWrite.FormatBulkRowTuple(local, prefix, jsonPaths);
            }
            AssertParameterCount(dialect.ProviderName, parameters.Count, maxParams);
            var sql = route.StandardWrite.BulkPrefixSql + string.Join(", ", rowTuples) + route.StandardWrite.BulkSuffixSql;
            await store.ExecuteNonQuery(session, sql, parameters, ct).ConfigureAwait(false);
            return;
        }

        // Generated identities require per-row returning receipts.
        // ReturnShape.ReturningTail with OnConflict supports a batched multi-statement Returning reader; other dialects fall back per-row.
        if (!dialect.SupportsBatchedStatements ||
            dialect.Upsert != UpsertShape.OnConflict ||
            dialect.Return != ReturnShape.ReturningTail ||
            route.Bound.IdentityRoots.Count != 1)
        {
            for (var local = 0; local < count; local++)
            {
                await RelationalGuardedWrite.Upsert(store, session, route, records[offset + local].Record, ct)
                    .ConfigureAwait(false);
            }
            return;
        }

        var allParameters = new SqlParameters();
        var statements = new string[count];
        var returningTail = $" RETURNING {dialect.QuoteIdent(route.Bound.IdentityRoots[0])}";

        for (var local = 0; local < count; local++)
        {
            var rec = records[offset + local].Record;
            var generated = isGenerated[local];
            var template = generated
                ? route.GeneratedInsert ?? route.StandardWrite
                : route.StandardWrite;
            var cmd = generated
                ? route.Bound.Commands.Insert(rec.Entity)
                : route.Bound.Commands.Update(rec.Entity);

            var rowPrefix = $"bulk_{local}_";
            RelationalGuardedWrite.BindWriteValues(route.Bound, cmd, template.Columns, rec.Managed, allParameters, rowPrefix);

            var valuesSql = FormatRowTuple(template.Columns, rowPrefix, prefix, jsonPaths);
            var insertColList = string.Join(", ", template.Columns.Select(static c => c.QuotedColumn));
            var baseInsert = $"INSERT INTO {route.QualifiedTable.Quoted} ({insertColList}) VALUES {valuesSql}";

            if (generated)
            {
                statements[local] = baseInsert + returningTail;
                continue;
            }

            statements[local] = baseInsert + route.StandardWrite.BulkSuffixSql + returningTail;
        }

        AssertParameterCount(dialect.ProviderName, allParameters.Count, maxParams);
        var batchSql = string.Join("; ", statements);
        var outcomes = await store.ExecuteBatchReturning(session, batchSql, allParameters, count, ct).ConfigureAwait(false);
        for (var local = 0; local < count; local++)
        {
            var (applied, returnedKey) = outcomes[local];
            var rec = records[offset + local].Record;
            if (isGenerated[local] && applied)
                route.Bound.AssignGenerated(rec.Entity, returnedKey);
        }
    }

    private static string FormatRowTuple(
        IReadOnlyList<CompiledColumnSlot> columns,
        string rowPrefix,
        string prefix,
        IRelationalJsonPaths? jsonPaths)
    {
        var tokens = new string[columns.Count];
        for (var i = 0; i < columns.Count; i++)
        {
            var token = $"{prefix}{rowPrefix}{i}";
            tokens[i] = columns[i].IsStructuredRoot && jsonPaths is not null
                ? jsonPaths.JsonParameterExpression(token)
                : token;
        }
        return "(" + string.Join(", ", tokens) + ")";
    }

    private static void AssertParameterCount(string providerName, int count, int maxParameters)
    {
        if (count > maxParameters)
            throw new InvalidOperationException(
                $"The {providerName} bulk dispatcher produced {count} parameters, exceeding its limit of {maxParameters}.");
    }
}
