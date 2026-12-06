using System.Data.Common;
using System.Globalization;
using Koan.Core.Failures;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Core.Failures;
using Koan.Data.Core.Naming;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Transactions;

namespace Koan.Data.Relational.Execution;

/// <summary>
/// Single-row write and guarded-write executor supporting both <see cref="UpsertShape.OnConflict"/> native
/// conflict predicates and transactional <see cref="UpsertShape.UpdateThenInsert"/> with single unique-conflict
/// retry (Rel §3 Guarded write, Rel §5).
/// </summary>
internal static class RelationalGuardedWrite
{
    internal static async Task SaveOne<TEntity, TKey>(
        RelationalStore<TEntity, TKey> store,
        RelationalSession session,
        RelationalRoutePlan<TEntity, TKey> route,
        StoredRecord<TEntity> record,
        CancellationToken ct,
        Filter? guard = null)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        if (route.Bound.SaveUpdatesInPlace(record.Entity))
        {
            await UpdateInPlace(store, session, route, record, ct).ConfigureAwait(false);
            return;
        }

        await Upsert(store, session, route, record, ct, guard).ConfigureAwait(false);
    }

    internal static async Task UpdateInPlace<TEntity, TKey>(
        RelationalStore<TEntity, TKey> store,
        RelationalSession session,
        RelationalRoutePlan<TEntity, TKey> route,
        StoredRecord<TEntity> record,
        CancellationToken ct)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var columns = route.Bound.Columns
            ?? throw new InvalidOperationException("An update in place applies to the Columns layout only (DATA-0183).");

        var affected = await UpdateById(store, session, route, record, guardSql: null, guardParameters: null, ct)
            .ConfigureAwait(false);
        if (affected != 0) return;

        throw new NotSupportedException(columns.KeyGenerated
            ? columns.GeneratedKeyAbsent(record.Entity.Id)
            : columns.UnmappedRequired(record.Entity.Id));
    }

    internal static async Task<int> UpdateById<TEntity, TKey>(
        RelationalStore<TEntity, TKey> store,
        RelationalSession session,
        RelationalRoutePlan<TEntity, TKey> route,
        StoredRecord<TEntity> record,
        string? guardSql,
        IReadOnlyList<object?>? guardParameters,
        CancellationToken ct)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var write = route.Bound.Commands.Update(record.Entity);
        if (write.Values.Count == 0)
            throw new NotSupportedException(route.Bound.Columns?.NoWritableColumn()
                ?? RelationalColumnsBinding.NoWritableColumnText(typeof(TEntity).Name, route.TableName));

        var parameters = new SqlParameters();
        var sql = BuildDynamicUpdateSql(route, record.Entity, write, record.Managed, guardSql, guardParameters, parameters);
        return await store.ExecuteNonQuery(session, sql, parameters, ct).ConfigureAwait(false);
    }

    internal static async Task<bool> InsertOnly<TEntity, TKey>(
        RelationalStore<TEntity, TKey> store,
        RelationalSession session,
        RelationalRoutePlan<TEntity, TKey> route,
        StoredRecord<TEntity> record,
        CancellationToken ct)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var entity = record.Entity;
        route.Bound.GuardForeignInsert(entity);

        var isDefault = IsDefaultKey<TEntity, TKey>(entity);
        var generated = route.Mapping.Identity.IsGenerated && isDefault;
        if (isDefault && !route.Mapping.Identity.IsGenerated)
            throw new NotSupportedException(
                $"{route.BindingPlan.Dialect.ProviderName} insert-only requires a non-default identity unless the mapping declares Generated.");

        var write = generated
            ? route.Bound.Commands.Insert(entity)
            : route.Bound.Commands.Update(entity);
        var template = generated
            ? route.GeneratedInsert ?? route.StandardWrite
            : route.StandardWrite;

        var parameters = new SqlParameters();
        BindWriteValues(route.Bound, entity, write, template.Columns, record.Managed, parameters, prefix: "c");

        try
        {
            if (generated)
            {
                var sql = template.InsertReturningSql
                    ?? throw new NotSupportedException(
                        $"{route.BindingPlan.Dialect.ProviderName} generated identity insert requires a scalar return shape.");
                var key = await store.ExecuteScalar(session, sql, parameters, ct).ConfigureAwait(false);
                if (key is null)
                    throw new InvalidOperationException($"{route.BindingPlan.Dialect.ProviderName} insert did not return its generated identity.");
                route.Bound.AssignGenerated(entity, key);
                return true;
            }

            if (await store.ExecuteNonQuery(session, template.InsertSql, parameters, ct).ConfigureAwait(false) != 1)
                throw new InvalidOperationException($"{route.BindingPlan.Dialect.ProviderName} insert did not return a single-row mutation receipt.");
            return true;
        }
        catch (Exception error) when (!generated && IsUniqueConflict(route.BindingPlan.Dialect.Store, error))
        {
            // Distinguish this table's identity conflict (returns false / Conflict) from secondary unique indexes or triggers.
            if (await store.ExistsById(session, route, entity.Id, ct).ConfigureAwait(false))
                return false;
            throw;
        }
    }

    internal static async Task Upsert<TEntity, TKey>(
        RelationalStore<TEntity, TKey> store,
        RelationalSession session,
        RelationalRoutePlan<TEntity, TKey> route,
        StoredRecord<TEntity> record,
        CancellationToken ct,
        Filter? guard = null)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var entity = record.Entity;
        var generated = route.Mapping.Identity.IsGenerated && IsDefaultKey<TEntity, TKey>(entity);
        if (generated)
        {
            var write = route.Bound.Commands.Insert(entity);
            var template = route.GeneratedInsert ?? route.StandardWrite;
            var sql = template.InsertReturningSql
                ?? throw new NotSupportedException(
                    $"{route.BindingPlan.Dialect.ProviderName} generated identity insert requires a scalar return shape.");
            var parameters = new SqlParameters();
            BindWriteValues(route.Bound, entity, write, template.Columns, record.Managed, parameters, prefix: "c");
            var key = await store.ExecuteScalar(session, sql, parameters, ct).ConfigureAwait(false);
            route.Bound.AssignGenerated(entity, key);
            return;
        }

        var writeCmd = route.Bound.Commands.Update(entity);
        var managed = record.Managed is { Count: > 0 } m ? m : null;

        // Shape 1: native conflict upsert (unguarded, or guarded OnConflict DO UPDATE ... WHERE ...)
        if (guard is null && route.StandardWrite.UpsertUnguardedSql is { } unguardedSql)
        {
            var parameters = new SqlParameters();
            BindWriteValues(route.Bound, entity, writeCmd, route.StandardWrite.Columns, managed, parameters, prefix: "c");
            await store.ExecuteNonQuery(session, unguardedSql, parameters, ct).ConfigureAwait(false);
            return;
        }

        if (guard is not null &&
            route.BindingPlan.Dialect.Upsert == UpsertShape.OnConflict &&
            route.StandardWrite.UpsertConflictPrefixSql is { } conflictPrefixSql)
        {
            var parameters = new SqlParameters();
            BindWriteValues(route.Bound, entity, writeCmd, route.StandardWrite.Columns, managed, parameters, prefix: "c");
            var (guardSql, guardParams) = route.TranslateGuard(
                guard,
                reservedParameters: parameters.Count,
                rowQualifier: route.QualifiedTable.Quoted);
            for (var i = 0; i < guardParams.Count; i++)
                parameters.Add($"p{i}", guardParams[i]);
            var sql = conflictPrefixSql + guardSql;
            var affected = await store.ExecuteNonQuery(session, sql, parameters, ct).ConfigureAwait(false);
            if (affected == 0)
                throw new CrossScopeWriteException(typeof(TEntity).Name);
            return;
        }

        // Shape 2: UpdateThenInsert (SQL Server), or guarded fallback on OnDuplicateKey / UpdateOrInsertMatching / DO NOTHING.
        await UpdateThenInsert(store, session, route, entity, writeCmd, managed, guard, ct).ConfigureAwait(false);
    }

    internal static async Task UpdateThenInsert<TEntity, TKey>(
        RelationalStore<TEntity, TKey> store,
        RelationalSession session,
        RelationalRoutePlan<TEntity, TKey> route,
        TEntity entity,
        RelationalCommandPlan writeCmd,
        IReadOnlyDictionary<string, object?>? managed,
        Filter? guard,
        CancellationToken ct)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        await using var tx = await store.BeginOperationTransaction(session, immediate: false, ct).ConfigureAwait(false);
        var work = session.WithTransaction(tx.Transaction);

        string? guardSql = null;
        IReadOnlyList<object?>? guardParams = null;
        if (guard is not null)
        {
            (guardSql, guardParams) = route.TranslateGuard(
                guard,
                reservedParameters: writeCmd.Values.Count + writeCmd.Identity.Count,
                rowQualifier: route.QualifiedTable.Quoted);
        }

        if (writeCmd.Values.Count > 0)
        {
            var updateParams = new SqlParameters();
            var updateSql = BuildDynamicUpdateSql(route, entity, writeCmd, managed, guardSql, guardParams, updateParams);
            if (await store.ExecuteNonQuery(work, updateSql, updateParams, ct).ConfigureAwait(false) > 0)
            {
                await tx.Commit(ct).ConfigureAwait(false);
                return;
            }
        }

        try
        {
            var insertParams = new SqlParameters();
            BindWriteValues(route.Bound, entity, writeCmd, route.StandardWrite.Columns, managed, insertParams, prefix: "c");
            await store.ExecuteNonQuery(work, route.StandardWrite.InsertSql, insertParams, ct).ConfigureAwait(false);
            await tx.Commit(ct).ConfigureAwait(false);
            return;
        }
        catch (Exception error) when (IsUniqueConflict(route.BindingPlan.Dialect.Store, error))
        {
            if (writeCmd.Values.Count > 0)
            {
                var retryParams = new SqlParameters();
                var retrySql = BuildDynamicUpdateSql(route, entity, writeCmd, managed, guardSql, guardParams, retryParams);
                if (await store.ExecuteNonQuery(work, retrySql, retryParams, ct).ConfigureAwait(false) > 0)
                {
                    await tx.Commit(ct).ConfigureAwait(false);
                    return;
                }
            }

            if (guardSql is not null && await store.ExistsById(work, route, entity.Id, ct).ConfigureAwait(false))
                throw new CrossScopeWriteException(typeof(TEntity).Name);
            throw;
        }
    }

    internal static void BindWriteValues<TEntity, TKey>(
        RelationalBoundModel<TEntity, TKey> bound,
        TEntity entity,
        RelationalCommandPlan write,
        IReadOnlyList<CompiledColumnSlot> slots,
        IReadOnlyDictionary<string, object?>? managed,
        SqlParameters parameters,
        string prefix)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var byRoot = new Dictionary<string, List<RelationalValue>>(slots.Count, StringComparer.Ordinal);
        foreach (var value in write.Identity)
        {
            if (!byRoot.TryGetValue(value.Binding.PhysicalPath.Name, out var list))
                byRoot[value.Binding.PhysicalPath.Name] = list = [];
            list.Add(value);
        }
        foreach (var value in write.Values)
        {
            if (!byRoot.TryGetValue(value.Binding.PhysicalPath.Name, out var list))
                byRoot[value.Binding.PhysicalPath.Name] = list = [];
            list.Add(value);
        }

        for (var i = 0; i < slots.Count; i++)
        {
            var slot = slots[i];
            object? boundValue = null;
            if (slot.ShadowManagedName is { } managedName)
            {
                boundValue = managed is not null && managed.TryGetValue(managedName, out var mv)
                    ? bound.Dialect.EncodeScalar(mv)
                    : null;
            }
            else if (slot.ShadowBinding is { } shadowBinding)
            {
                boundValue = bound.EncodeShadowValue(shadowBinding, entity);
            }
            else if (byRoot.TryGetValue(slot.ColumnName, out var items))
            {
                boundValue = items.Any(static item => item.Binding.PhysicalPath.IsNested)
                    ? bound.NestedRoot(items)
                    : bound.Parameter(items.Single(), managed);
            }
            parameters.Add($"{prefix}{i}", boundValue);
        }
    }

    internal static bool IsUniqueConflict(StoreProfile profile, Exception error)
    {
        if (profile.Failures is not { } map) return false;
        var meaning = map.Classify(error, out _);
        return meaning.Kind == AdapterFailureKind.Conflict &&
               Equals(meaning.FamilyKind, DataFailureKind.UniqueConflict);
    }

    internal static bool IsDefaultKey<TEntity, TKey>(TEntity model)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull =>
        EqualityComparer<TKey>.Default.Equals(model.Id, default!) || (model.Id is string text && text.Length == 0);

    private static string BuildDynamicUpdateSql<TEntity, TKey>(
        RelationalRoutePlan<TEntity, TKey> route,
        TEntity entity,
        RelationalCommandPlan write,
        IReadOnlyDictionary<string, object?>? managed,
        string? guardSql,
        IReadOnlyList<object?>? guardParameters,
        SqlParameters parameters)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var dialect = route.BindingPlan.Dialect;
        var jsonPaths = route.BindingPlan.JsonPaths;
        var prefix = dialect.ParameterPrefix();

        var assignments = new List<string>();
        var idx = 0;
        foreach (var group in write.Values.GroupBy(static v => v.Binding.PhysicalPath.Name, StringComparer.Ordinal))
        {
            var col = dialect.QuoteIdent(group.Key);
            var nested = group.Where(static v => v.Binding.PhysicalPath.IsNested).ToArray();
            if (nested.Length == 0)
            {
                var value = group.Single();
                var name = $"set_{idx++}";
                parameters.Add(name, route.Bound.Parameter(value, managed));
                var expr = route.Bound.IsStructuredRoot(group.Key) && jsonPaths is not null
                    ? jsonPaths.JsonParameterExpression($"{prefix}{name}")
                    : $"{prefix}{name}";
                assignments.Add($"{col} = {expr}");
                continue;
            }

            if (jsonPaths is null)
                throw new NotSupportedException(
                    $"Provider '{dialect.ProviderName}' does not support partial JSON path updates on '{group.Key}'.");

            var exprBuilder = $"COALESCE({col}, '{{}}')";
            foreach (var value in nested)
            {
                var name = $"set_{idx++}";
                var fieldName = StorageNameGenerator.IssueFieldName(string.Join('.', value.Binding.PhysicalPath.Segments));
                if (jsonPaths.PatchBindsTypedScalars)
                {
                    var isStructured = value.Binding.Shape == MappingValueShape.Object;
                    parameters.Add(name, isStructured
                        ? route.Bound.JsonParameter(value)
                        : value.Value switch
                        {
                            Guid g => g.ToString("D", CultureInfo.InvariantCulture),
                            DateTime dt => dt.ToString("O", CultureInfo.InvariantCulture),
                            _ => ComparableScalarEncoding.EncodeComparand(value.Value)
                        });
                    exprBuilder = jsonPaths.Patch(
                        new SqlOperand(exprBuilder),
                        fieldName,
                        $"{prefix}{name}",
                        isStructured);
                }
                else
                {
                    parameters.Add(name, route.Bound.JsonParameter(value));
                    exprBuilder = jsonPaths.Patch(
                        new SqlOperand(exprBuilder),
                        fieldName,
                        $"{prefix}{name}");
                }
            }
            assignments.Add($"{col} = {exprBuilder}");
        }

        if (jsonPaths is { MaxDepth: 1 } && route.Bound.RootObjectColumn is not null)
        {
            foreach (var slot in route.StandardWrite.ValueColumns)
            {
                if (slot.ShadowManagedName is { } managedName)
                {
                    if (managed is not null && managed.TryGetValue(managedName, out var mv))
                    {
                        var name = $"set_{idx++}";
                        parameters.Add(name, dialect.EncodeScalar(mv));
                        assignments.Add($"{slot.QuotedColumn} = {prefix}{name}");
                    }
                }
                else if (slot.ShadowBinding is { } shadowBinding)
                {
                    var name = $"set_{idx++}";
                    parameters.Add(name, route.Bound.EncodeShadowValue(shadowBinding, entity));
                    assignments.Add($"{slot.QuotedColumn} = {prefix}{name}");
                }
            }
        }

        var idClauses = new List<string>(write.Identity.Count);
        for (var i = 0; i < write.Identity.Count; i++)
        {
            var idVal = write.Identity[i];
            var name = $"key_{i}";
            parameters.Add(name, route.Bound.Parameter(idVal));
            idClauses.Add($"{dialect.QuoteIdent(idVal.Binding.PhysicalPath.Name)} = {prefix}{name}");
        }

        if (guardParameters is not null)
        {
            for (var i = 0; i < guardParameters.Count; i++)
                parameters.Add($"p{i}", guardParameters[i]);
        }

        return $"UPDATE {route.QualifiedTable.Quoted} SET {string.Join(", ", assignments)} WHERE ({string.Join(" AND ", idClauses)})" +
               (string.IsNullOrEmpty(guardSql) ? string.Empty : $" AND ({guardSql})");
    }
}
