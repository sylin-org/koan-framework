using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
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
        CancellationToken ct,
        Filter? guard = null)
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
                await RelationalGuardedWrite.SaveOne(store, work, route, record, ct, guard).ConfigureAwait(false);
            await tx.Commit(ct).ConfigureAwait(false);
            return;
        }

        var dialect = route.BindingPlan.Dialect;
        var canBatchMultiRow = guard is null
            ? route.StandardWrite.BulkPrefixSql is not null &&
              route.StandardWrite.BulkSuffixSql is not null &&
              dialect.Upsert is UpsertShape.OnConflict or UpsertShape.OnDuplicateKey or UpsertShape.UpdateOrInsertMatching
            : (dialect.Upsert == UpsertShape.UpdateOrInsertMatching &&
               route.StandardWrite.BulkPrefixSql is not null &&
               route.StandardWrite.BulkMergeOnClause is not null &&
               route.StandardWrite.BulkMergeUpdateSet is not null) ||
              (dialect.Upsert == UpsertShape.OnConflict &&
               route.StandardWrite.UpsertConflictPrefixSql is not null &&
               route.StandardWrite.BulkPrefixSql is not null &&
               route.StandardWrite.BulkSuffixSql is not null);

        if (!canBatchMultiRow)
        {
            foreach (var (_, record) in records)
                await RelationalGuardedWrite.Upsert(store, work, route, record, ct, guard).ConfigureAwait(false);
            await tx.Commit(ct).ConfigureAwait(false);
            return;
        }

        string? guardSql = null;
        IReadOnlyList<object?>? guardParams = null;
        if (guard is not null)
        {
            var qualifier = dialect.Upsert == UpsertShape.UpdateOrInsertMatching
                ? "\"__t\""
                : route.QualifiedTable.Quoted;
            (guardSql, guardParams) = route.TranslateGuard(guard, reservedParameters: 0, rowQualifier: qualifier);
        }

        var managedCount = records[0].Record.Managed?.Count ?? 0;
        var colsPerRow = Math.Max(1, route.StandardWrite.Columns.Count + managedCount);
        var maxParams = route.BindingPlan.MaxParameters ?? FallbackMaxParameters;
        var budget = Math.Max(1, maxParams > ParameterHeadroom * 2 ? maxParams - ParameterHeadroom : maxParams / 2);
        if (guardParams is { Count: > 0 })
            budget = Math.Max(1, budget - guardParams.Count);
        if (colsPerRow + (guardParams?.Count ?? 0) > maxParams)
        {
            // One row alone binds more than a statement may: no multi-row statement can hold it, so each row is its own write.
            foreach (var (_, record) in records)
                await RelationalGuardedWrite.Upsert(store, work, route, record, ct, guard).ConfigureAwait(false);
            await tx.Commit(ct).ConfigureAwait(false);
            return;
        }
        var chunkSize = Math.Max(1, Math.Min(DefaultBatchCap, budget / colsPerRow));
        if (dialect.Upsert == UpsertShape.UpdateOrInsertMatching)
            chunkSize = Math.Min(chunkSize, 200);

        for (var offset = 0; offset < records.Count; offset += chunkSize)
        {
            var count = Math.Min(chunkSize, records.Count - offset);
            await DispatchChunk(store, work, route, records, offset, count, maxParams, guard, guardSql, guardParams, ct)
                .ConfigureAwait(false);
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
        Filter? guard,
        string? guardSql,
        IReadOnlyList<object?>? guardParams,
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
            if (dialect.Upsert == UpsertShape.UpdateOrInsertMatching || guard is not null)
            {
                var seenKeys = new HashSet<TKey>(count);
                for (var local = 0; local < count; local++)
                {
                    if (!seenKeys.Add(records[offset + local].Key.Identity))
                    {
                        for (var fallback = 0; fallback < count; fallback++)
                        {
                            await RelationalGuardedWrite.Upsert(
                                store, session, route, records[offset + fallback].Record, ct, guard)
                                .ConfigureAwait(false);
                        }
                        return;
                    }
                }
            }

            if (dialect.Upsert == UpsertShape.UpdateOrInsertMatching)
            {
                var mergeParameters = new SqlParameters();
                var mergeRows = new string[count];
                var cols = route.StandardWrite.Columns;
                for (var local = 0; local < count; local++)
                {
                    var rec = records[offset + local].Record;
                    var cmd = route.Bound.Commands.Update(rec.Entity);
                    RelationalGuardedWrite.BindWriteValues(
                        route.Bound, rec.Entity, cmd, cols, rec.Managed, mergeParameters, prefix: $"bulk_{local}_");
                }
                var inlineTextBlobs = CanInlineTextBlobs(cols, mergeParameters, count);
                for (var local = 0; local < count; local++)
                {
                    mergeRows[local] = route.StandardWrite.FormatMergeRowSelect(
                        local, prefix, includeAliases: local == 0, jsonPaths, inlineTextBlobs);
                }
                if (guardParams is not null)
                {
                    for (var i = 0; i < guardParams.Count; i++)
                        mergeParameters.Add($"p{i}", guardParams[i]);
                }
                AssertParameterCount(dialect.ProviderName, mergeParameters.Count, maxParams);
                var suffix = guardSql is null
                    ? route.StandardWrite.BulkSuffixSql
                    : route.StandardWrite.BuildGuardedMergeSuffix(guardSql);
                var mergeSql = route.StandardWrite.BulkPrefixSql + string.Join(" UNION ALL ", mergeRows) + suffix;
                var mergeAffected = await store.ExecuteNonQuery(session, mergeSql, mergeParameters, ct).ConfigureAwait(false);
                if (guard is not null && mergeAffected != count)
                    throw new CrossScopeWriteException(typeof(TEntity).Name);
                return;
            }

            var parameters = new SqlParameters();
            var rowTuples = new string[count];
            for (var local = 0; local < count; local++)
            {
                var rec = records[offset + local].Record;
                var cmd = route.Bound.Commands.Update(rec.Entity);
                RelationalGuardedWrite.BindWriteValues(
                    route.Bound, rec.Entity, cmd, route.StandardWrite.Columns, rec.Managed, parameters, prefix: $"bulk_{local}_");
                rowTuples[local] = route.StandardWrite.FormatBulkRowTuple(local, prefix, jsonPaths);
            }
            if (guardParams is not null)
            {
                for (var i = 0; i < guardParams.Count; i++)
                    parameters.Add($"p{i}", guardParams[i]);
            }
            AssertParameterCount(dialect.ProviderName, parameters.Count, maxParams);
            var bulkSuffix = guardSql is null
                ? route.StandardWrite.BulkSuffixSql
                : $"{route.StandardWrite.BulkSuffixSql} WHERE {guardSql}";
            var sql = route.StandardWrite.BulkPrefixSql + string.Join(", ", rowTuples) + bulkSuffix;
            var affected = await store.ExecuteNonQuery(session, sql, parameters, ct).ConfigureAwait(false);
            if (guard is not null && affected != count)
                throw new CrossScopeWriteException(typeof(TEntity).Name);
            return;
        }

        // Generated identities require per-row returning receipts.
        // ReturnShape.ReturningTail with OnConflict supports a batched multi-statement Returning reader; other dialects fall back per-row.
        if (guard is not null ||
            !dialect.SupportsBatchedStatements ||
            dialect.Upsert != UpsertShape.OnConflict ||
            dialect.Return != ReturnShape.ReturningTail ||
            route.Bound.IdentityRoots.Count != 1)
        {
            for (var local = 0; local < count; local++)
            {
                await RelationalGuardedWrite.Upsert(store, session, route, records[offset + local].Record, ct, guard)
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
            RelationalGuardedWrite.BindWriteValues(route.Bound, rec.Entity, cmd, template.Columns, rec.Managed, allParameters, rowPrefix);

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

    private static bool CanInlineTextBlobs(
        IReadOnlyList<CompiledColumnSlot> columns,
        SqlParameters parameters,
        int rowCount)
    {
        var items = parameters.Items;
        if (items.Count != columns.Count * rowCount) return false;
        for (var j = 0; j < columns.Count; j++)
        {
            var slot = columns[j];
            if (!slot.IsStructuredRoot || !string.Equals(slot.StoreType, "BLOB SUB_TYPE TEXT", StringComparison.OrdinalIgnoreCase))
                continue;
            for (var row = 0; row < rowCount; row++)
            {
                var value = items[row * columns.Count + j].Value;
                if (value is string text && text.Length <= 8_000) continue;
                if (value is null or DBNull) continue;
                return false;
            }
        }
        return true;
    }

    private static void AssertParameterCount(string providerName, int count, int maxParameters)
    {
        if (count > maxParameters)
            throw new InvalidOperationException(
                $"The {providerName} bulk dispatcher produced {count} parameters, exceeding its limit of {maxParameters}.");
    }
}
