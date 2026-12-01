using System.Data.Common;
using Koan.Core.Capabilities;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Core.Scope;
using Koan.Data.Relational;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Execution;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;
using Koan.Data.Relational.Transactions;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.DuckDb.Runtime;

internal sealed class DuckDbRepository<TEntity, TKey> : RelationalRepositoryBase<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private readonly DuckDbRoute _route;
    private readonly DuckDbAdapterFactory _factory;
    private readonly DuckDbConnections _connections;
    private readonly DuckDbRepositoryDialect _repositoryDialect;

    internal DuckDbRepository(IServiceProvider services, DuckDbRoute route, DuckDbAdapterFactory factory)
        : base(
            services,
            route.Policy,
            new RelationalSchemaPolicy
            {
                Ddl = route.Options.DdlPolicy,
                Matching = route.Options.SchemaMatching,
                AllowProductionDdl = route.Options.AllowProductionDdl,
                DefaultSchema = "main",
                StorageLifecycle = route.Policy.StorageLifecycle,
                Access = route.Policy.Access
            },
            Infrastructure.Constants.MaximumPlans)
    {
        _route = route;
        _factory = factory;
        _connections = services.GetRequiredService<DuckDbConnections>();
        _repositoryDialect = new DuckDbRepositoryDialect(_connections, _route);
    }

    protected override string ProviderName => Infrastructure.Constants.Provider;

    protected override IRelationalRepositoryDialect RepositoryDialect => _repositoryDialect;

    public override void Describe(ICapabilities capabilities) => DuckDbFeatures.Describe(capabilities);

    // DuckDB's JSON functions read a VARCHAR column, so a Columns-layout JSON value held as text stays queryable (DATA-0183).
    protected override bool JsonTextColumnsQueryable => true;

    /// <summary>
    /// The table as the catalog holds it (DATA-0183), read on the unit's connection when one is ambient and otherwise on
    /// a non-creating one, so an absent database file is reported as an absent table and is never created.
    /// </summary>
    protected override async Task<RelationalTableShape?> DescribeCatalog(
        RelationalEntityPlan<TEntity, TKey> plan,
        CancellationToken ct)
    {
        using var turn = await EnterTransactionTurn(ct).ConfigureAwait(false);
        await using var ddl = Ddl(plan);
        return await ddl.DescribeCatalog(CatalogTable(plan), ct).ConfigureAwait(false);
    }

    public override async Task<MutationResult<TEntity, TKey>> Insert(TEntity model, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        var plan = await BoundPlan(ct).ConfigureAwait(false);
        GuardForeignInsert(plan, model);
        if (EqualityComparer<TKey>.Default.Equals(model.Id, default!) && !plan.Mapping.Identity.IsGenerated)
            throw new NotSupportedException(
                "DuckDB insert-only requires a non-default identity unless the mapping declares Generated. Assign the entity identity before insertion.");
        SourcePlan.Demand(DataOperationEffect.Write, "insert");
        await Ready(plan, ct).ConfigureAwait(false);
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        return await InsertCore(session, plan, model, ct).ConfigureAwait(false);
    }

    protected override string ResolveTableName() =>
        ((INamingProvider)_factory).ResolveStorage(typeof(TEntity), EntityContext.Current?.Partition, Services);

    protected override StorageAddress DefaultStorageAddress(string table) => StorageAddress.From(table);

    protected override void ValidateDeclaredMapping(MappingPlan mapping)
    {
        var scope = Scope.For(typeof(TEntity));
        if (scope.HasLogicalFields || ManagedFieldRegistry.ForType(typeof(TEntity)).Count != 0)
            throw new NotSupportedException(
                $"Explicit DuckDB mapping for '{typeof(TEntity).Name}' requires explicit bindings for framework-managed fields.");
    }

    protected override RelationalEntityPlan<TEntity, TKey> CreateEntityPlan(MappingPlan mapping) =>
        new DuckDbEntityPlan<TEntity, TKey>(mapping, Scope);

    protected override RelationalUnit? CurrentTransactionUnit() =>
        _connections.CurrentUnit(_route.ConnectionString, _route.Source);

    protected override async Task<DbConnection> OpenConnection(CancellationToken ct)
    {
        var connection = _connections.Create(_route.ConnectionString, _route.Source);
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

    // WEB-0074 defense in depth: outside an ambient RW hold, raw reads run on a dedicated connection fenced with
    // BEGIN TRANSACTION READ ONLY (ReadOnlyDuckDbTransaction). Inside a hold, the read takes its turn on the hold's
    // connection so it sees uncommitted writes while ValidateRawRead applies RawSql.RequireReadOnlyBatchFence.
    protected override async Task<RelationalSession> OpenReadOnlySession(CancellationToken ct)
    {
        if (CurrentTransactionUnit() is { IsHeld: true })
            return await OpenSession(ct).ConfigureAwait(false);

        var connection = _connections.Create(_route.ConnectionString, _route.Source);
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await using var begin = connection.CreateCommand();
            begin.CommandText = "BEGIN TRANSACTION READ ONLY";
            await begin.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            var transaction = new ReadOnlyDuckDbTransaction(connection);
            return new RelationalSession(
                connection,
                transaction,
                ownedConnection: true,
                inCallerTransaction: false,
                ownedTransaction: true);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    protected override async Task Provision(RelationalEntityPlan<TEntity, TKey> plan, CancellationToken ct)
    {
        using var turn = await EnterTransactionTurn(ct).ConfigureAwait(false);
        await using var ddl = Ddl(plan);
        await Schema.EnsureCreatedAsync(
            plan.Mapping, ddl, DuckDbStoreFeatures.Instance, SchemaPolicy, ct).ConfigureAwait(false);
    }

    protected override async Task<RelationalSchemaValidation> ValidateSchema(
        RelationalEntityPlan<TEntity, TKey> plan,
        CancellationToken ct)
    {
        using var turn = await EnterTransactionTurn(ct).ConfigureAwait(false);
        await using var ddl = Ddl(plan);
        return await Schema.ValidateAsync(
            plan.Mapping, ddl, DuckDbStoreFeatures.Instance, SchemaPolicy, ct).ConfigureAwait(false);
    }

    protected override async Task Validate(RelationalEntityPlan<TEntity, TKey> plan, CancellationToken ct)
    {
        using var turn = await EnterTransactionTurn(ct).ConfigureAwait(false);
        await using var ddl = Ddl(plan);
        var validation = await Schema.ValidateAsync(
            plan.Mapping, ddl, DuckDbStoreFeatures.Instance, SchemaPolicy, ct).ConfigureAwait(false);
        if (ddl.DatabaseUnreachable)
            throw CreateSchemaMismatchException(
                validation.Plan.Table,
                [new RelationalSchemaFinding(
                    "Database",
                    RelationalSchemaFindingKind.Absent,
                    "The DuckDB database is absent or cannot be opened without creating it.",
                    Corrective: true)]);
        if (!validation.IsServiceable) throw CreateSchemaMismatchException(validation.Plan.Table, validation.Corrective);
    }

    protected override async Task UpsertCore(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        TEntity model,
        CancellationToken ct)
    {
        var generated = plan.Mapping.Identity.IsGenerated && EqualityComparer<TKey>.Default.Equals(model.Id, default!);
        var write = generated ? plan.Commands.Insert(model) : plan.Commands.Update(model);
        var parameters = new SqlParameters();
        var sql = PrepareInsert(plan, write, includeConflict: !generated, parameters);
        if (generated)
        {
            sql += $" RETURNING {DuckDbDialect.Quote(plan.IdentityRoots.Single())}";
            plan.AssignGenerated(model, await ExecuteScalar(session, sql, parameters, ct).ConfigureAwait(false));
            return;
        }
        var affected = await ExecuteNonQuery(session, sql, parameters, ct).ConfigureAwait(false);
        if (affected == 0 && ManagedFieldWriteScope.Current is { Count: > 0 })
            throw new InvalidOperationException("The write was rejected as a cross-scope write.");
    }

    protected override async Task UpsertManyCore(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        IReadOnlyList<TEntity> models,
        CancellationToken ct)
    {
        var writeRoots = plan.Mapping.Bindings
            .Select(static binding => binding.PhysicalPath.Name)
            .Distinct(StringComparer.Ordinal)
            .Count();
        var parametersPerItem = Math.Max(1, writeRoots + (ManagedFieldWriteScope.Current?.Count ?? 0));
        var dispatchSize = Math.Max(1, Math.Min(
            Infrastructure.Constants.MaximumRowsPerStatement,
            Infrastructure.Constants.MaximumParameters / parametersPerItem));
        for (var offset = 0; offset < models.Count; offset += dispatchSize)
        {
            var count = Math.Min(dispatchSize, models.Count - offset);
            await UpsertDispatch(session, plan, models, offset, count, ct).ConfigureAwait(false);
        }
    }

    protected override string BuildUpdateSet(
        RelationalEntityPlan<TEntity, TKey> plan,
        TEntity model,
        IReadOnlyList<RelationalValue> values,
        SqlParameters parameters,
        string prefix)
    {
        var assignments = new List<string>();
        var index = 0;
        foreach (var group in values.GroupBy(static value => value.Binding.PhysicalPath.Name, StringComparer.Ordinal))
        {
            var root = DuckDbDialect.Quote(group.Key);
            var nested = group.Where(static value => value.Binding.PhysicalPath.IsNested).ToArray();
            if (nested.Length == 0)
            {
                var value = group.Single();
                var name = $"{prefix}{index++}";
                parameters.Add(name, plan.Parameter(value));
                assignments.Add($"{root} = " + (plan.IsStructuredRoot(group.Key) ? $"json(${name})" : $"${name}"));
                continue;
            }
            // A merge-patch per written path, folded onto the stored document. The patch text is built
            // application-side from the value's JSON, because DuckDB has no json_set to reach one path.
            var expression = $"COALESCE({root}, '{{}}')";
            foreach (var value in nested)
            {
                var name = $"{prefix}{index++}";
                parameters.Add(name, plan.JsonParameter(value));
                var patch = PatchObject(value.Binding.PhysicalPath.Segments, $"json(${name})");
                expression = $"json_merge_patch({expression}, {patch})";
            }
            assignments.Add($"{root} = {expression}");
        }
        return string.Join(", ", assignments);
    }

    private async Task<MutationResult<TEntity, TKey>> InsertCore(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        TEntity model,
        CancellationToken ct)
    {
        var generated = plan.Mapping.Identity.IsGenerated && EqualityComparer<TKey>.Default.Equals(model.Id, default!);
        var write = generated ? plan.Commands.Insert(model) : plan.Commands.Update(model);
        var parameters = new SqlParameters();
        var sql = PrepareInsert(plan, write, includeConflict: false, parameters);
        if (generated)
        {
            sql += $" RETURNING {DuckDbDialect.Quote(plan.IdentityRoots.Single())}";
            var key = await ExecuteScalar(session, sql, parameters, ct).ConfigureAwait(false);
            if (key is null)
                throw new InvalidOperationException("DuckDB insert did not return its generated identity.");
            plan.AssignGenerated(model, key);
            return new(model.Id, MutationOutcome.Inserted, model, DataCommitOutcome.Committed);
        }

        var keys = string.Join(", ", write.Identity.Select(value => DuckDbDialect.Quote(value.Binding.PhysicalPath.Name)));
        sql += $" ON CONFLICT ({keys}) DO NOTHING";
        var affected = await ExecuteNonQuery(session, sql, parameters, ct).ConfigureAwait(false);
        if (affected == 1)
            return new(model.Id, MutationOutcome.Inserted, model, DataCommitOutcome.Committed);
        if (affected == 0 && await IdentityExists(session, plan, model.Id, ct).ConfigureAwait(false))
            return new(model.Id, MutationOutcome.Conflict, null, DataCommitOutcome.NotCommitted);
        throw new InvalidOperationException("DuckDB insert did not return a single-row mutation receipt.");
    }

    private async Task<bool> IdentityExists(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        TKey id,
        CancellationToken ct)
    {
        var parameters = new SqlParameters();
        var predicate = BuildIdentityPredicate(plan, plan.Commands.Get(id).Identity, "key_", parameters);
        var sql = $"SELECT 1 FROM {plan.QualifiedTable} WHERE {predicate} LIMIT 1";
        return await ExecuteScalar(session, sql, parameters, ct).ConfigureAwait(false) is not null;
    }

    private DuckDbDdlExecutor Ddl(RelationalEntityPlan<TEntity, TKey> plan) =>
        new(_route, _connections, ((DuckDbEntityPlan<TEntity, TKey>)plan).Dialect);

    private async Task UpsertDispatch(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        IReadOnlyList<TEntity> models,
        int offset,
        int count,
        CancellationToken ct)
    {
        var generated = new bool[count];
        var statements = new string[count];
        var requiresOutcomes = ManagedFieldWriteScope.Current is { Count: > 0 };
        for (var local = 0; local < count; local++)
        {
            var model = models[offset + local];
            generated[local] = plan.Mapping.Identity.IsGenerated &&
                               EqualityComparer<TKey>.Default.Equals(model.Id, default!);
            requiresOutcomes |= generated[local];
        }

        if (!requiresOutcomes)
        {
            // One native multi-row upsert: the shared write shape lets every row ride a single
            // INSERT ... VALUES (...), (...) ON CONFLICT statement, which is DuckDB's bulk path.
            var allParameters = new SqlParameters();
            for (var local = 0; local < count; local++)
            {
                var write = plan.Commands.Update(models[offset + local]);
                statements[local] = PrepareInsert(
                    plan,
                    write,
                    includeConflict: true,
                    allParameters,
                    $"bulk_{offset + local}_");
            }
            if (allParameters.Count > Infrastructure.Constants.MaximumParameters)
                throw new InvalidOperationException(
                    $"The DuckDB bulk dispatcher produced {allParameters.Count} parameters; its calculated native bound is invalid.");
            var sql = MultiRowUpsert(statements);
            await ExecuteNonQuery(session, sql, allParameters, ct).ConfigureAwait(false);
            return;
        }

        // Outcomes (generated identity or scope guards) must be read back per row, and DuckDB executes one
        // statement per command, so this path is a per-row loop inside the caller's transaction.
        for (var local = 0; local < count; local++)
        {
            var model = models[offset + local];
            var write = generated[local] ? plan.Commands.Insert(model) : plan.Commands.Update(model);
            var rowParameters = new SqlParameters();
            var rowSql = PrepareInsert(
                plan,
                write,
                includeConflict: !generated[local],
                rowParameters,
                $"bulk_{offset + local}_");
            rowSql += $" RETURNING {DuckDbDialect.Quote(plan.IdentityRoots[0])}";
            var key = await ExecuteScalar(session, rowSql, rowParameters, ct).ConfigureAwait(false);
            var applied = key is not null;
            if (generated[local] && applied) plan.AssignGenerated(model, key);
            if (!applied && ManagedFieldWriteScope.Current is { Count: > 0 })
                throw new InvalidOperationException("The write was rejected as a cross-scope write.");
        }
    }

    private static string MultiRowUpsert(IReadOnlyList<string> statements)
    {
        if (statements.Count == 0) throw new ArgumentException("A native DuckDB dispatch cannot be empty.", nameof(statements));
        const string valuesToken = " VALUES ";
        const string conflictToken = " ON CONFLICT ";
        var firstValues = statements[0].IndexOf(valuesToken, StringComparison.Ordinal);
        if (firstValues < 0) throw new InvalidOperationException("The DuckDB upsert plan is missing its VALUES clause.");
        var firstConflict = statements[0].IndexOf(conflictToken, firstValues + valuesToken.Length, StringComparison.Ordinal);
        var prefix = statements[0][..(firstValues + valuesToken.Length)];
        var suffix = firstConflict < 0 ? string.Empty : statements[0][firstConflict..];
        var rows = new string[statements.Count];
        for (var index = 0; index < statements.Count; index++)
        {
            var values = statements[index].IndexOf(valuesToken, StringComparison.Ordinal);
            var conflict = statements[index].IndexOf(conflictToken, values + valuesToken.Length, StringComparison.Ordinal);
            if (values < 0 || (firstConflict < 0) != (conflict < 0) ||
                conflict >= 0 && !string.Equals(statements[index][conflict..], suffix, StringComparison.Ordinal))
                throw new InvalidOperationException("A DuckDB native bulk dispatch requires one consistent write shape.");
            rows[index] = statements[index][(values + valuesToken.Length)..(conflict < 0 ? statements[index].Length : conflict)];
        }
        return prefix + string.Join(", ", rows) + suffix;
    }

    private static string PrepareInsert(
        RelationalEntityPlan<TEntity, TKey> plan,
        RelationalCommandPlan write,
        bool includeConflict,
        SqlParameters parameters,
        string parameterPrefix = "insert_")
    {
        var all = write.Identity.Concat(write.Values).ToArray();
        var groups = all.GroupBy(static value => value.Binding.PhysicalPath.Name, StringComparer.Ordinal).ToArray();
        var columns = new List<string>(groups.Length);
        var values = new List<string>(groups.Length);
        var parameter = 0;
        foreach (var group in groups)
        {
            var items = group.ToArray();
            var name = $"{parameterPrefix}{parameter++}";
            columns.Add(DuckDbDialect.Quote(group.Key));
            var value = items.Any(static item => item.Binding.PhysicalPath.IsNested)
                ? plan.NestedRoot(items)
                : plan.Parameter(items.Single());
            parameters.Add(name, value);
            values.Add(plan.IsStructuredRoot(group.Key) ? $"json(${name})" : $"${name}");
        }
        var sql = $"INSERT INTO {plan.QualifiedTable} ({string.Join(", ", columns)}) " +
                  $"VALUES ({string.Join(", ", values)})";
        if (!includeConflict) return sql;

        var keys = string.Join(", ", write.Identity.Select(value => DuckDbDialect.Quote(value.Binding.PhysicalPath.Name)));
        var assignments = ConflictAssignments(plan, write.Values);
        sql += assignments.Count == 0
            ? $" ON CONFLICT ({keys}) DO NOTHING"
            : $" ON CONFLICT ({keys}) DO UPDATE SET {string.Join(", ", assignments)}";
        if (ManagedFieldWriteScope.Current is { Count: > 0 } managed)
        {
            var guards = new List<string>(managed.Count);
            var index = 0;
            foreach (var pair in managed)
            {
                var name = $"{parameterPrefix}managed_{index++}";
                parameters.Add(name, ComparableScalarEncoding.EncodeComparand(pair.Value));
                var path = plan.ManagedPath(pair.Key, pair.Value?.GetType() ?? typeof(string))
                    .Replace("koan_row.", plan.QualifiedTable + ".", StringComparison.Ordinal);
                guards.Add($"{path} = ${name}");
            }
            sql += $" WHERE {string.Join(" AND ", guards)}";
        }
        return sql;
    }

    private static IReadOnlyList<string> ConflictAssignments(
        RelationalEntityPlan<TEntity, TKey> plan,
        IReadOnlyList<RelationalValue> values)
    {
        var assignments = new List<string>();
        foreach (var group in values.GroupBy(static value => value.Binding.PhysicalPath.Name, StringComparer.Ordinal))
        {
            var root = DuckDbDialect.Quote(group.Key);
            var nested = group.Where(static value => value.Binding.PhysicalPath.IsNested).ToArray();
            if (nested.Length == 0)
            {
                assignments.Add($"{root} = excluded.{root}");
                continue;
            }
            // DuckDB has no json_set; a nested merge is a merge-patch whose patch carries only the written
            // paths, built server-side from the row the insert brought (excluded).
            var expression = $"COALESCE({plan.QualifiedTable}.{root}, '{{}}')";
            foreach (var value in nested)
            {
                var path = DuckDbDialect.JsonPath(value.Binding.PhysicalPath.Segments).Replace("'", "''", StringComparison.Ordinal);
                var patch = PatchObject(value.Binding.PhysicalPath.Segments, $"json_extract(excluded.{root}, '{path}')");
                expression = $"json_merge_patch({expression}, {patch})";
            }
            assignments.Add($"{root} = {expression}");
        }
        return assignments;
    }

    /// <summary>Nests a leaf SQL expression into <c>json_object</c> calls shaped like the path.</summary>
    private static string PatchObject(IReadOnlyList<string> segments, string leaf)
    {
        var expression = leaf;
        for (var index = segments.Count - 1; index >= 0; index--)
            expression = $"json_object('{DuckDbDialect.JsonPath([segments[index]])[2..].Replace("\"", string.Empty, StringComparison.Ordinal)}', {expression})";
        return expression;
    }

    /// <summary>DuckDB binds strictly by CLR shape. Enum parameters use the same names as stored documents.</summary>
    private static object? NormalizeValue(object? value) => value is Enum enumValue
        ? EnumStorageEncoding.Format(enumValue)
        : value;

    private sealed class DuckDbRepositoryDialect(DuckDbConnections connections, DuckDbRoute route)
        : IRelationalRepositoryDialect
    {
        public string ParameterPrefix => "$";
        public bool StripParameterSigil => true;
        public Func<object?, object?>? NormalizeParameter => NormalizeValue;
        public string? RowAlias => "koan_row";
        public string FastClearVerb => "DELETE FROM";
        public bool SupportsSavepoints => false;
        public int MaximumIdentityTerms => Infrastructure.Constants.MaximumRowsPerStatement;

        // The framework's sorter puts NULL first ascending and last descending; DuckDB's default is
        // the reverse, so every ordered term states its placement.
        public string FormatOrderTerm(string expr, bool desc) =>
            $"{expr} {(desc ? "DESC NULLS LAST" : "ASC NULLS FIRST")}";

        public string QualifyConditionForWrite(string cond, string qualifiedTable) =>
            cond.Replace("koan_row.", qualifiedTable + ".", StringComparison.Ordinal);

        public void ValidateRawRead(string sql, bool isPredicateFragment)
        {
            if (connections.CurrentUnit(route.ConnectionString, route.Source) is { IsHeld: true })
            {
                RawSql.RequireReadOnlyBatchFence(sql, isPredicateFragment);
                return;
            }
            RawSql.RequireSingleStatement(sql);
            if (isPredicateFragment)
                RawSql.RequireBalancedParentheses(sql);
        }
    }
}
