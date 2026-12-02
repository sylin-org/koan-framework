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
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.Sqlite.Runtime;

internal sealed partial class SqliteRepository<TEntity, TKey> :
    RelationalRepositoryBase<TEntity, TKey>,
    IMutationOutcomeRepository<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private readonly SqliteRoute _route;
    private readonly SqliteAdapterFactory _factory;
    private readonly SqliteConnections _connections;

    internal SqliteRepository(IServiceProvider services, SqliteRoute route, SqliteAdapterFactory factory)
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
        _connections = services.GetRequiredService<SqliteConnections>();
    }

    protected override string ProviderName => Infrastructure.Constants.Provider;

    protected override IRelationalRepositoryDialect RepositoryDialect => SqliteRepositoryDialect.Instance;

    protected override IRelationalStoreFeatures StoreFeatures => SqliteStoreFeatures.Instance;

    protected override IRelationalFullTextDialect FullTextDialect => SqliteFullTextDialect.Instance;

    public override void Describe(ICapabilities capabilities) => SqliteFeatures.Describe(capabilities);

    // SQLite's JSON functions read a TEXT column, so a Columns-layout JSON value held as text stays queryable (DATA-0183).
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
            throw new NotSupportedException("SQLite insert-only requires a non-default identity unless the mapping declares Generated. Assign the entity identity before insertion.");
        SourcePlan.Demand(DataOperationEffect.Write, "insert");
        await Ready(plan, ct).ConfigureAwait(false);
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        return await InsertCore(session, plan, model, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The insert or update a save was (DATA-0166): whether the row exists is read inside the write's own transaction,
    /// which holds the write lock from its start, so the answer cannot be overtaken. Inside a hold it joins the hold.
    /// </summary>
    public async Task<MutationResult<TEntity, TKey>> UpsertWithOutcome(TEntity model, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        var plan = await BoundPlan(ct).ConfigureAwait(false);
        await Ready(plan, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, "upsert with outcome");
        // A Columns table whose key the store generates, or which refuses inserts, is updated in place (DATA-0183).
        if (SaveUpdatesInPlace(plan, model))
        {
            await using var s = await OpenSession(ct).ConfigureAwait(false);
            await UpdateInPlace(s, plan, model, ct).ConfigureAwait(false);
            return new(model.Id, MutationOutcome.Updated, model, DataCommitOutcome.Committed);
        }
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        await using var tx = await BeginOperationTransaction(session, immediate: true, ct).ConfigureAwait(false);
        var work = session.WithTransaction(tx.Transaction);
        var generated = plan.Mapping.Identity.IsGenerated && EqualityComparer<TKey>.Default.Equals(model.Id, default!);
        var existed = !generated && await GetCore(work, plan, model.Id, ct).ConfigureAwait(false) is not null;
        await UpsertCore(work, plan, model, ct).ConfigureAwait(false);
        await tx.Commit(ct).ConfigureAwait(false);
        return new(model.Id, existed ? MutationOutcome.Updated : MutationOutcome.Inserted, model, DataCommitOutcome.Committed);
    }

    protected override string ResolveTableName() =>
        ((INamingProvider)_factory).ResolveStorage(typeof(TEntity), EntityContext.Current?.Partition, Services);

    protected override StorageAddress DefaultStorageAddress(string table) => StorageAddress.From(table);

    protected override void ValidateDeclaredMapping(MappingPlan mapping)
    {
        var scope = Scope.For(typeof(TEntity));
        if (scope.HasLogicalFields || ManagedFieldRegistry.ForType(typeof(TEntity)).Count != 0)
            throw new NotSupportedException(
                $"Explicit SQLite mapping for '{typeof(TEntity).Name}' requires explicit bindings for framework-managed fields.");
    }

    protected override RelationalEntityPlan<TEntity, TKey> CreateEntityPlan(MappingPlan mapping) =>
        new SqliteEntityPlan<TEntity, TKey>(mapping, Scope);

    protected override RelationalUnit? CurrentTransactionUnit() =>
        _connections.CurrentUnit(_route.ConnectionString, _route.Source);

    private bool IsReadOnlySource => _route.Policy.Access == DataSourceAccess.ReadOnly;

    private bool PreserveJournalMode =>
        _route.Policy.StorageLifecycle == StorageLifecycle.External || IsReadOnlySource;

    protected override async Task<DbConnection> OpenConnection(CancellationToken ct) =>
        await _connections.Open(
                _route.ConnectionString,
                _route.Source,
                ct,
                nonCreating: IsReadOnlySource,
                preserveJournalMode: PreserveJournalMode)
            .ConfigureAwait(false);

    // The connection a raw read runs on (WEB-0074): the engine refuses any write through it. query_only is connection
    // state and a pooled connection goes back to its pool still holding it, so this one is never pooled - it is closed
    // for real when the read ends and no ordinary caller can inherit the mode. It never joins an atomic commit: the
    // mode would fence the unit's own writes, so a raw read inside the scope sees committed state only. A hold is
    // different: the read takes its turn on the unit's connection, fenced for that turn alone, so it sees what the hold
    // wrote and still cannot write (DATA-0166).
    protected override async Task<RelationalSession> OpenReadOnlySession(CancellationToken ct)
    {
        if (CurrentTransactionUnit() is { IsHeld: true } unit)
        {
            var turn = await unit.Enter(ct).ConfigureAwait(false);
            try
            {
                await SetQueryOnly(unit.Connection, unit.Transaction, on: true, ct).ConfigureAwait(false);
                return new RelationalSession(
                    unit.Connection,
                    unit.Transaction,
                    ownedConnection: false,
                    inCallerTransaction: true,
                    ownedTransaction: false,
                    turn: turn,
                    onDisposeAsync: () => new ValueTask(SetQueryOnly(unit.Connection, unit.Transaction, on: false, CancellationToken.None)));
            }
            catch
            {
                turn.Dispose();
                throw;
            }
        }

        var connection = await _connections.Open(
                _route.ConnectionString,
                _route.Source,
                ct,
                nonCreating: IsReadOnlySource,
                pooled: false,
                preserveJournalMode: PreserveJournalMode)
            .ConfigureAwait(false);
        try
        {
            await SetQueryOnly(connection, transaction: null, on: true, ct).ConfigureAwait(false);
            return new RelationalSession(
                connection,
                transaction: null,
                ownedConnection: true,
                inCallerTransaction: false);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    protected override ValueTask<DbTransaction> BeginLocalTransactionAsync(
        DbConnection connection,
        bool immediate,
        CancellationToken ct) =>
        immediate
            ? ValueTask.FromResult<DbTransaction>(((SqliteConnection)connection).BeginTransaction(deferred: false))
            : connection.BeginTransactionAsync(ct);

    protected override async Task Provision(RelationalEntityPlan<TEntity, TKey> plan, CancellationToken ct)
    {
        using var turn = await EnterTransactionTurn(ct).ConfigureAwait(false);
        await using var ddl = Ddl(plan);
        await Schema.EnsureCreatedAsync(
            plan.Mapping, ddl, SqliteStoreFeatures.Instance, SchemaPolicy, ct).ConfigureAwait(false);
    }

    protected override async Task<RelationalSchemaValidation> ValidateSchema(
        RelationalEntityPlan<TEntity, TKey> plan,
        CancellationToken ct)
    {
        using var turn = await EnterTransactionTurn(ct).ConfigureAwait(false);
        await using var ddl = Ddl(plan);
        return await Schema.ValidateAsync(
            plan.Mapping, ddl, SqliteStoreFeatures.Instance, SchemaPolicy, ct).ConfigureAwait(false);
    }

    protected override async Task Validate(RelationalEntityPlan<TEntity, TKey> plan, CancellationToken ct)
    {
        using var turn = await EnterTransactionTurn(ct).ConfigureAwait(false);
        await using var ddl = Ddl(plan);
        var validation = await Schema.ValidateAsync(
            plan.Mapping, ddl, SqliteStoreFeatures.Instance, SchemaPolicy, ct).ConfigureAwait(false);
        if (ddl.DatabaseUnreachable)
            throw CreateSchemaMismatchException(
                validation.Plan.Table,
                [new RelationalSchemaFinding(
                    "Database",
                    RelationalSchemaFindingKind.Absent,
                    "The SQLite database is absent or cannot be opened without creating it.",
                    Corrective: true)]);
        if (!validation.IsServiceable) throw CreateSchemaMismatchException(validation.Plan.Table, validation.Corrective);
    }

    protected override async Task<bool> HasLexicalIndexCore(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct)
    {
        await using var ddl = Ddl(plan);
        return await ddl.HasLexicalIndex(table, lexical, ct).ConfigureAwait(false);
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
            sql += $" RETURNING {SqliteDialect.Quote(plan.IdentityRoots.Single())}";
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
            var root = SqliteDialect.Quote(group.Key);
            var nested = group.Where(static value => value.Binding.PhysicalPath.IsNested).ToArray();
            if (nested.Length == 0)
            {
                var value = group.Single();
                var name = $"{prefix}{index++}";
                parameters.Add(name, plan.Parameter(value));
                assignments.Add($"{root} = " + (plan.IsStructuredRoot(group.Key) ? $"json(@{name})" : $"@{name}"));
                continue;
            }
            var expression = $"COALESCE({root}, '{{}}')";
            foreach (var value in nested)
            {
                var name = $"{prefix}{index++}";
                parameters.Add(name, plan.JsonParameter(value));
                var path = SqliteDialect.JsonPath(value.Binding.PhysicalPath.Segments).Replace("'", "''", StringComparison.Ordinal);
                expression = $"json_set({expression}, '{path}', json(@{name}))";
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
        // Override any external table conflict policy, including REPLACE. A trigger's IGNORE is
        // not an identity collision receipt, so zero affected rows remain an unverified failure.
        sql = sql.Insert("INSERT".Length, " OR ABORT");
        try
        {
            if (generated)
            {
                sql += $" RETURNING {SqliteDialect.Quote(plan.IdentityRoots.Single())}";
                var key = await ExecuteScalar(session, sql, parameters, ct).ConfigureAwait(false);
                if (key is null)
                    throw new InvalidOperationException("SQLite insert did not return its generated identity.");
                plan.AssignGenerated(model, key);
            }
            else if (await ExecuteNonQuery(session, sql, parameters, ct).ConfigureAwait(false) != 1)
                throw new InvalidOperationException("SQLite insert did not return a single-row mutation receipt.");
        }
        catch (SqliteException error) when (IsIdentityCollision(error, plan))
        {
            return new(model.Id, MutationOutcome.Conflict, null, DataCommitOutcome.NotCommitted);
        }
        return new(model.Id, MutationOutcome.Inserted, model, DataCommitOutcome.Committed);
    }

    private static bool IsIdentityCollision(SqliteException error, RelationalEntityPlan<TEntity, TKey> plan)
    {
        if (error.SqliteExtendedErrorCode != Infrastructure.Constants.PrimaryKeyConstraint) return false;
        // The code alone could describe a different table's key violation inside an external trigger.
        // Match schema names only. Unknown diagnostics remain failures rather than guessed conflicts.
        var target = string.Join(", ", plan.IdentityRoots.Select(root => $"{plan.Mapping.Container.Name}.{root}"));
        return error.Message.EndsWith(
            $"'{Infrastructure.Constants.UniqueConstraintFailure}{target}'.", StringComparison.Ordinal);
    }

    private static Task SetQueryOnly(DbConnection connection, DbTransaction? transaction, bool on, CancellationToken ct) =>
        AdoCommands.ExecuteAsync(
            connection,
            $"PRAGMA query_only = {(on ? "ON" : "OFF")}",
            parameters: null,
            transaction,
            ct);

    // An ambient partition names a different table of the same entity, so a declared index name is qualified for it.
    private SqliteDdlExecutor Ddl(RelationalEntityPlan<TEntity, TKey> plan) => new(
        _route,
        _connections,
        ((SqliteEntityPlan<TEntity, TKey>)plan).Dialect,
        partitioned: !string.IsNullOrWhiteSpace(EntityContext.Current?.Partition));

    private async Task UpsertDispatch(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        IReadOnlyList<TEntity> models,
        int offset,
        int count,
        CancellationToken ct)
    {
        var allParameters = new SqlParameters();
        var generated = new bool[count];
        var statements = new string[count];
        var requiresOutcomes = ManagedFieldWriteScope.Current is { Count: > 0 };
        for (var local = 0; local < count; local++)
        {
            var model = models[offset + local];
            generated[local] = plan.Mapping.Identity.IsGenerated &&
                               EqualityComparer<TKey>.Default.Equals(model.Id, default!);
            requiresOutcomes |= generated[local];
            var write = generated[local] ? plan.Commands.Insert(model) : plan.Commands.Update(model);
            statements[local] = PrepareInsert(
                plan,
                write,
                includeConflict: !generated[local],
                allParameters,
                $"bulk_{offset + local}_");
        }
        if (allParameters.Count > Infrastructure.Constants.MaximumParameters)
            throw new InvalidOperationException(
                $"The SQLite bulk dispatcher produced {allParameters.Count} parameters; its calculated native bound is invalid.");
        if (!requiresOutcomes)
        {
            var sql = MultiRowUpsert(statements);
            await ExecuteNonQuery(session, sql, allParameters, ct).ConfigureAwait(false);
            return;
        }

        var batchSql = string.Join(
            "; ",
            statements.Select(statement => statement +
                $" RETURNING {SqliteDialect.Quote(plan.IdentityRoots[0])}"));
        await using var command = (SqliteCommand)session.CreateCommand();
        command.CommandText = batchSql;
        foreach (var (name, value) in allParameters.Items)
        {
            var bound = value is Enum enumValue ? EnumStorageEncoding.Format(enumValue) : value;
            command.Parameters.AddWithValue("@" + name, bound ?? DBNull.Value);
        }
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        for (var local = 0; local < count; local++)
        {
            var applied = await reader.ReadAsync(ct).ConfigureAwait(false);
            if (generated[local] && applied) plan.AssignGenerated(models[offset + local], reader.GetValue(0));
            if (!applied && ManagedFieldWriteScope.Current is { Count: > 0 })
                throw new InvalidOperationException("The write was rejected as a cross-scope write.");
            if (local + 1 < count) await reader.NextResultAsync(ct).ConfigureAwait(false);
        }
    }

    private static string MultiRowUpsert(IReadOnlyList<string> statements)
    {
        if (statements.Count == 0) throw new ArgumentException("A native SQLite dispatch cannot be empty.", nameof(statements));
        const string valuesToken = " VALUES ";
        const string conflictToken = " ON CONFLICT ";
        var firstValues = statements[0].IndexOf(valuesToken, StringComparison.Ordinal);
        if (firstValues < 0) throw new InvalidOperationException("The SQLite upsert plan is missing its VALUES clause.");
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
                throw new InvalidOperationException("A SQLite native bulk dispatch requires one consistent write shape.");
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
            columns.Add(SqliteDialect.Quote(group.Key));
            var value = items.Any(static item => item.Binding.PhysicalPath.IsNested)
                ? plan.NestedRoot(items)
                : plan.Parameter(items.Single());
            parameters.Add(name, value);
            values.Add(plan.IsStructuredRoot(group.Key) ? $"json(@{name})" : $"@{name}");
        }
        var sql = $"INSERT INTO {plan.QualifiedTable} ({string.Join(", ", columns)}) " +
                  $"VALUES ({string.Join(", ", values)})";
        if (!includeConflict) return sql;

        var keys = string.Join(", ", write.Identity.Select(value => SqliteDialect.Quote(value.Binding.PhysicalPath.Name)));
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
                guards.Add($"{path} = @{name}");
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
            var root = SqliteDialect.Quote(group.Key);
            var nested = group.Where(static value => value.Binding.PhysicalPath.IsNested).ToArray();
            if (nested.Length == 0)
            {
                assignments.Add($"{root} = excluded.{root}");
                continue;
            }
            var expression = $"COALESCE({plan.QualifiedTable}.{root}, '{{}}')";
            foreach (var value in nested)
            {
                var path = SqliteDialect.JsonPath(value.Binding.PhysicalPath.Segments).Replace("'", "''", StringComparison.Ordinal);
                expression = $"json_set({expression}, '{path}', json(excluded.{root} -> '{path}'))";
            }
            assignments.Add($"{root} = {expression}");
        }
        return assignments;
    }

    private sealed class SqliteRepositoryDialect : IRelationalRepositoryDialect
    {
        internal static SqliteRepositoryDialect Instance { get; } = new();

        public string? RowAlias => "koan_row";
        public bool ConditionalUpdateUsesRowAlias => true;
        public bool ConditionalDeleteUsesRowAlias => true;
        public string FastClearVerb => "DELETE FROM";
        public int MaximumIdentityTerms => Infrastructure.Constants.MaximumIdentityTerms;

        public bool CanBindUnboundedIdentitySet<TPlanEntity, TPlanKey>(
            RelationalEntityPlan<TPlanEntity, TPlanKey> plan,
            IReadOnlyList<TPlanKey> ids)
            where TPlanEntity : class, IEntity<TPlanKey>
            where TPlanKey : notnull => JsonIdentities(plan, ids) is not null;

        public string? FormatIdentitySet<TPlanEntity, TPlanKey>(
            RelationalEntityPlan<TPlanEntity, TPlanKey> plan,
            IReadOnlyList<TPlanKey> ids,
            string prefix,
            SqlParameters parameters)
            where TPlanEntity : class, IEntity<TPlanKey>
            where TPlanKey : notnull
        {
            if (JsonIdentities(plan, ids) is not { } json) return null;
            var name = $"{prefix}ids";
            parameters.Add(name, json);
            return $"({SqliteDialect.Quote(plan.IdentityRoots[0])} IN (SELECT value FROM json_each(@{name})))";
        }

        private static string? JsonIdentities<TPlanEntity, TPlanKey>(
            RelationalEntityPlan<TPlanEntity, TPlanKey> plan,
            IReadOnlyList<TPlanKey> ids)
            where TPlanEntity : class, IEntity<TPlanKey>
            where TPlanKey : notnull
        {
            if (plan.IdentityRoots.Count != 1) return null;
            var keys = new object?[ids.Count];
            for (var index = 0; index < ids.Count; index++)
                keys[index] = plan.Parameter(plan.Commands.Get(ids[index]).Identity.Single());
            return SqliteDialect.JsonSet(keys);
        }
    }
}
