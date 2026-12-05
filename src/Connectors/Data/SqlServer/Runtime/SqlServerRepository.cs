using System.Data.Common;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Relational;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Execution;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;
using Koan.Data.Relational.Transactions;
using Microsoft.Data.SqlClient;

namespace Koan.Data.Connector.SqlServer.Runtime;

internal sealed class SqlServerRepository<TEntity, TKey> : RelationalRepositoryBase<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private readonly SqlServerRepositoryOptions _options;
    private readonly RelationalTransactionHub? _transactions;

    public SqlServerRepository(
        IServiceProvider services,
        SqlServerRepositoryOptions options,
        RelationalTransactionHub? transactions = null)
        : base(
            services,
            options.SourcePlan,
            new RelationalSchemaPolicy
            {
                Ddl = options.DdlPolicy,
                Matching = options.SchemaMatching,
                AllowProductionDdl = options.AllowProductionDdl,
                DefaultSchema = options.Schema,
                StorageLifecycle = options.SourcePlan.StorageLifecycle,
                Access = options.SourcePlan.Access
            })
    {
        _options = options;
        _transactions = transactions;
    }

    protected override string ProviderName => Infrastructure.Constants.Provider;
    protected override IRelationalRepositoryDialect RepositoryDialect => SqlServerRepositoryDialect.Instance;

    protected override bool SupportsFastCount => true;
    protected override FilterSupport BaseFilterSupport => SqlServerFeatures.SetBoundFilterSupport;

    // SQL Server's JSON_VALUE/OPENJSON functions read nvarchar columns, so Columns-layout JSON values in text stay queryable (DATA-0183).
    protected override bool JsonTextColumnsQueryable => true;

    /// <summary>
    /// The table as the catalog holds it (DATA-0183), read over the repository's own session rules.
    /// </summary>
    protected override async Task<RelationalTableShape?> DescribeCatalog(
        RelationalEntityPlan<TEntity, TKey> plan,
        CancellationToken ct)
    {
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        return await new SqlServerDdlExecutor(
                (SqlConnection)session.Connection,
                (SqlServerDialect)plan.Dialect,
                (SqlTransaction?)session.Transaction)
            .DescribeCatalog(CatalogTable(plan), ct).ConfigureAwait(false);
    }

    protected override RelationalEntityPlan<TEntity, TKey> CreateEntityPlan(MappingPlan mapping) =>
        new SqlServerEntityPlan<TEntity, TKey>(mapping, _options, Scope);

    protected override RelationalUnit? CurrentTransactionUnit() =>
        _transactions?.CurrentUnit(_options.ConnectionString, _options.Source);

    protected override async Task<DbConnection> OpenConnection(CancellationToken ct) =>
        await OpenSql(ct).ConfigureAwait(false);

    /// <summary>
    /// Opens a read-only fenced session (WEB-0074). Outside an ambient unit, begins an explicit <see cref="SqlTransaction"/>
    /// that unconditionally rolls back on dispose (rolling back even transactional DDL on SQL Server); inside an ambient
    /// RW unit, issues <c>SAVE TRANSACTION koan_raw_ro</c> and unconditionally rolls back to that savepoint on dispose.
    /// Combined with <see cref="RawSql.RequireReadOnlyBatchFence"/> on <see cref="SqlServerRepositoryDialect.ValidateRawRead"/>.
    /// </summary>
    protected override async Task<RelationalSession> OpenReadOnlySession(CancellationToken ct)
    {
        if (CurrentTransactionUnit() is { } unit)
        {
            var turn = await unit.Enter(ct).ConfigureAwait(false);
            try
            {
                const string savepoint = "koan_raw_ro";
                await AdoCommands.Execute(
                    unit.Connection,
                    RepositoryDialect.SavepointSql(savepoint),
                    parameters: null,
                    unit.Transaction,
                    ct,
                    RepositoryDialect.ParameterPrefix,
                    RepositoryDialect.StripParameterSigil,
                    RepositoryDialect.NormalizeParameter).ConfigureAwait(false);
                return new RelationalSession(
                    unit.Connection,
                    unit.Transaction,
                    ownedConnection: false,
                    inCallerTransaction: true,
                    ownedTransaction: false,
                    turn: turn,
                    onDisposeAsync: async () =>
                    {
                        try
                        {
                            await AdoCommands.Execute(
                                unit.Connection,
                                RepositoryDialect.RollbackSavepointSql(savepoint),
                                parameters: null,
                                unit.Transaction,
                                CancellationToken.None,
                                RepositoryDialect.ParameterPrefix,
                                RepositoryDialect.StripParameterSigil,
                                RepositoryDialect.NormalizeParameter).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is DbException or InvalidOperationException)
                        {
                            // Preserve original exception if outer transaction already aborted.
                        }
                    });
            }
            catch
            {
                turn.Dispose();
                throw;
            }
        }

        var connection = await OpenSql(ct).ConfigureAwait(false);
        SqlTransaction? tx = null;
        try
        {
            tx = (SqlTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            return new RelationalSession(
                connection,
                tx,
                ownedConnection: true,
                inCallerTransaction: false,
                ownedTransaction: true,
                onDisposeAsync: async () =>
                {
                    try
                    {
                        await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is DbException or InvalidOperationException)
                    {
                        // Preserve original exception if SQL Server already rolled back the transaction.
                    }
                });
        }
        catch
        {
            if (tx is not null) await tx.DisposeAsync().ConfigureAwait(false);
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public override async Task<MutationResult<TEntity, TKey>> Insert(TEntity model, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        var plan = (SqlServerEntityPlan<TEntity, TKey>)await BoundPlan(ct).ConfigureAwait(false);
        GuardForeignInsert(plan, model);
        var unassigned = EqualityComparer<TKey>.Default.Equals(model.Id, default!);
        if (unassigned && !plan.Mapping.Identity.IsGenerated)
            throw new NotSupportedException(
                "SQL Server insert-only requires a non-default identity unless the mapping declares Generated. " +
                "Assign the entity identity before insertion.");
        SourcePlan.Demand(DataOperationEffect.Write, "insert");
        await Ready(plan, ct).ConfigureAwait(false);
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        return await InsertCore(session, plan, model, unassigned, ct).ConfigureAwait(false);
    }

    private async Task<MutationResult<TEntity, TKey>> InsertCore(
        RelationalSession session,
        SqlServerEntityPlan<TEntity, TKey> plan,
        TEntity model,
        bool unassigned,
        CancellationToken ct)
    {
        if (unassigned)
        {
            var generated = BuildInsert(plan, plan.Commands.Insert(model));
            var output = $" OUTPUT INSERTED.{SqlServerDialect.Quote(plan.IdentityRoots.Single())}";
            var index = generated.Sql.IndexOf(" VALUES", StringComparison.Ordinal);
            var sql = generated.Sql.Insert(index, output);
            var key = await ExecuteScalar(session, sql, generated.Parameters, ct).ConfigureAwait(false);
            if (key is null or DBNull)
                throw new InvalidOperationException("SQL Server insert did not return its generated identity.");
            plan.AssignGenerated(model, key);
            return new(model.Id, MutationOutcome.Inserted, model, DataCommitOutcome.Committed);
        }

        var write = plan.Commands.Update(model);
        var prepared = BuildInsert(plan, write);
        try
        {
            var affected = await ExecuteNonQuery(session, prepared.Sql, prepared.Parameters, ct).ConfigureAwait(false);
            if (affected == 1)
                return new(model.Id, MutationOutcome.Inserted, model, DataCommitOutcome.Committed);
            throw new InvalidOperationException(
                $"SQL Server insert did not return a single-row mutation receipt ({affected} rows).");
        }
        catch (SqlException error) when (error.Number == SqlServerFailureClassifier.UniqueConstraintViolation)
        {
            if (await IdentityExists(session, plan, write.Identity, ct).ConfigureAwait(false))
                return new(model.Id, MutationOutcome.Conflict, null, DataCommitOutcome.NotCommitted);
            throw;
        }
    }

    protected override async Task<CountResult?> TryFastCount(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        CancellationToken ct)
    {
        var estimate = await ExecuteScalarInt64(
            session,
            "SELECT SUM(p.row_count) FROM sys.dm_db_partition_stats p " +
            "WHERE p.object_id = OBJECT_ID(@table) AND p.index_id IN (0,1)",
            new SqlParameters().Add("table", plan.QualifiedTable),
            ct).ConfigureAwait(false);
        if (estimate == 0)
            estimate = await CountExactCore(session, plan, where: null, [], ct).ConfigureAwait(false);
        return CountResult.Estimate(estimate);
    }

    protected override async Task UpsertCore(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        TEntity model,
        CancellationToken ct)
    {
        var sqlPlan = (SqlServerEntityPlan<TEntity, TKey>)plan;
        var generated = sqlPlan.Mapping.Identity.IsGenerated &&
                        EqualityComparer<TKey>.Default.Equals(model.Id, default!);
        var command = generated ? sqlPlan.Commands.Insert(model) : sqlPlan.Commands.Update(model);
        var insert = BuildInsert(sqlPlan, command);
        if (generated)
        {
            var output = $" OUTPUT INSERTED.{SqlServerDialect.Quote(sqlPlan.IdentityRoots.Single())}";
            var index = insert.Sql.IndexOf(" VALUES", StringComparison.Ordinal);
            var sql = insert.Sql.Insert(index, output);
            var key = await ExecuteScalar(session, sql, insert.Parameters, ct).ConfigureAwait(false);
            sqlPlan.AssignGenerated(model, key);
            return;
        }

        var parameters = insert.Parameters;
        var set = BuildUpdateSet(sqlPlan, model, command.Values, parameters, "update_");
        var identity = BuildIdentityPredicate(sqlPlan, command.Identity, "key_", parameters);
        var managed = BuildManagedGuard(sqlPlan, parameters);
        var updateWhere = identity + (managed.Length == 0 ? string.Empty : $" AND {managed}");
        var update = $"UPDATE {sqlPlan.QualifiedTable} SET {set} WHERE {updateWhere}; ";
        // No row to update, so this writer inserts. A primary-key violation (2627) means the row exists after all, either
        // inserted since by another writer, whose row is committed by the time the insert fails, or held by another scope:
        // the update runs again, and a row it still cannot touch is the other scope's. A row deleted again by then stays
        // deleted, the delete having come after this write.
        var sqlText = update + "IF @@ROWCOUNT = 0 BEGIN " +
                      $"BEGIN TRY {insert.Sql}; END TRY " +
                      "BEGIN CATCH IF ERROR_NUMBER() <> 2627 THROW; " + update +
                      $"IF @@ROWCOUNT = 0 AND EXISTS (SELECT 1 FROM {sqlPlan.QualifiedTable} WHERE {identity}) " +
                      "THROW 50001, 'cross-scope write', 1; END CATCH END";
        try
        {
            await ExecuteNonQuery(session, sqlText, parameters, ct).ConfigureAwait(false);
        }
        catch (SqlException error) when (error.Number == 50001)
        {
            throw new CrossScopeWriteException(typeof(TEntity).Name, error);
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
        var parameterIndex = 0;
        foreach (var group in values.GroupBy(static value => value.Binding.PhysicalPath.Name, StringComparer.Ordinal))
        {
            var root = SqlServerDialect.Quote(group.Key);
            var nested = group.Where(static value => value.Binding.PhysicalPath.IsNested).ToArray();
            if (nested.Length == 0)
            {
                var value = group.Single();
                var name = $"{prefix}{parameterIndex++}";
                parameters.Add(name, plan.Parameter(value));
                assignments.Add($"{root} = @{name}");
                continue;
            }
            var expression = $"COALESCE({root}, N'{{}}')";
            foreach (var value in nested)
            {
                var name = $"{prefix}{parameterIndex++}";
                var structured = value.Binding.Shape == MappingValueShape.Object;
                parameters.Add(name, structured
                    ? plan.JsonParameter(value)
                    : ComparableScalarEncoding.EncodeComparand(value.Value));
                var parameter = structured ? $"JSON_QUERY(@{name})" : $"@{name}";
                expression = $"JSON_MODIFY({expression}, {RelationalJsonPath.Literal(value.Binding.PhysicalPath.Segments, storedSpelling: true)}, {parameter})";
            }
            assignments.Add($"{root} = {expression}");
        }
        return string.Join(", ", assignments);
    }

    protected override async Task Provision(RelationalEntityPlan<TEntity, TKey> plan, CancellationToken ct)
    {
        if (CurrentTransactionUnit() is { } unit)
        {
            using var turn = await unit.Enter(ct).ConfigureAwait(false);
            await Schema.EnsureCreated(
                plan.Mapping,
                new SqlServerDdlExecutor(
                    (SqlConnection)unit.Connection,
                    (SqlServerDialect)plan.Dialect,
                    (SqlTransaction)unit.Transaction),
                SqlServerStoreFeatures.Instance,
                SchemaPolicy,
                ct).ConfigureAwait(false);
            return;
        }

        await using var connection = await OpenOrCreate(ct).ConfigureAwait(false);
        await Schema.EnsureCreated(
            plan.Mapping,
            new SqlServerDdlExecutor(connection, (SqlServerDialect)plan.Dialect),
            SqlServerStoreFeatures.Instance,
            SchemaPolicy,
            ct).ConfigureAwait(false);
    }

    protected override async Task<RelationalSchemaValidation> ValidateSchema(
        RelationalEntityPlan<TEntity, TKey> plan,
        CancellationToken ct)
    {
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        return await Schema.Validate(
            plan.Mapping,
            new SqlServerDdlExecutor(
                (SqlConnection)session.Connection,
                (SqlServerDialect)plan.Dialect,
                (SqlTransaction?)session.Transaction),
            SqlServerStoreFeatures.Instance,
            SchemaPolicy,
            ct).ConfigureAwait(false);
    }

    private async Task<bool> IdentityExists(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        IEnumerable<RelationalValue> identity,
        CancellationToken ct)
    {
        var parameters = new SqlParameters();
        var predicate = BuildIdentityPredicate(plan, identity, "exists_", parameters);
        var found = await ExecuteScalar(
            session,
            $"SELECT TOP (1) 1 FROM {plan.QualifiedTable} WHERE {predicate}",
            parameters,
            ct).ConfigureAwait(false);
        return found is not null and not DBNull;
    }

    private static PreparedWrite BuildInsert(SqlServerEntityPlan<TEntity, TKey> plan, RelationalCommandPlan command)
    {
        var groups = command.Identity.Concat(command.Values)
            .GroupBy(static value => value.Binding.PhysicalPath.Name, StringComparer.Ordinal).ToArray();
        var parameters = new SqlParameters();
        var columns = new List<string>(groups.Length);
        var values = new List<string>(groups.Length);
        for (var index = 0; index < groups.Length; index++)
        {
            var group = groups[index].ToArray();
            var name = $"insert_{index}";
            columns.Add(SqlServerDialect.Quote(group[0].Binding.PhysicalPath.Name));
            parameters.Add(name, group.Any(static value => value.Binding.PhysicalPath.IsNested)
                ? plan.NestedRoot(group)
                : plan.Parameter(group[0]));
            values.Add($"@{name}");
        }
        return new PreparedWrite(
            $"INSERT INTO {plan.QualifiedTable} ({string.Join(", ", columns)}) VALUES ({string.Join(", ", values)})",
            parameters);
    }

    // The server answered and the credentials work; the Koan database does not exist yet. Managed
    // lifecycle creates it against master before the first schema DDL, so a fresh
    // zero-configuration server provisions instead of failing (SqlError 4060).
    private async Task<SqlConnection> OpenOrCreate(CancellationToken ct)
    {
        try
        {
            return await OpenSql(ct).ConfigureAwait(false);
        }
        // A missing database surfaces as 4060 (cannot open) or as login failure 18456/State 38
        // (explicitly specified database could not be opened) depending on where TDS rejects it.
        catch (SqlException error) when (error.Number == 4060 || (error.Number == 18456 && error.State == 38))
        {
            var builder = new SqlConnectionStringBuilder(_options.ConnectionString);
            var catalog = builder.InitialCatalog;
            builder.InitialCatalog = "master";
            await using var maintenance = new SqlConnection(builder.ConnectionString);
            await maintenance.OpenAsync(ct).ConfigureAwait(false);
            await using var create = new SqlCommand(
                $"IF DB_ID(N'{catalog.Replace("'", "''")}') IS NULL CREATE DATABASE [{catalog.Replace("]", "]]")}];",
                maintenance);
            await create.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            return await OpenSql(ct).ConfigureAwait(false);
        }
    }

    private async Task<SqlConnection> OpenSql(CancellationToken ct)
    {
        var connection = new SqlConnection(_options.ConnectionString);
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

    private sealed record PreparedWrite(string Sql, SqlParameters Parameters);
}

internal sealed class SqlServerRepositoryDialect : IRelationalRepositoryDialect
{
    internal static SqlServerRepositoryDialect Instance { get; } = new();

    private SqlServerRepositoryDialect() { }

    public Func<object?, object?>? NormalizeParameter => SqlServerDateTime.Exact;
    public string CountExpression => "COUNT_BIG(1)";
    public string FastClearVerb => "TRUNCATE TABLE";

    public string SavepointSql(string name) => $"SAVE TRANSACTION {name}";
    public string RollbackSavepointSql(string name) => $"ROLLBACK TRANSACTION {name}";
    public string? ReleaseSavepointSql(string name) => null;

    public string LimitOne(string sql) =>
        sql.StartsWith("SELECT ", StringComparison.OrdinalIgnoreCase)
            ? "SELECT TOP (1) " + sql["SELECT ".Length..]
            : sql;

    public string PageClause(int offset, int pageSize) =>
        $"OFFSET {offset} ROWS FETCH NEXT {pageSize} ROWS ONLY";

    // SQL Server sorts NULL first ascending and last descending, matching the framework's in-memory sorter.
    public string FormatOrderTerm(string expr, bool desc) => $"{expr} {(desc ? "DESC" : "ASC")}";

    public bool CanBindUnboundedIdentitySet<TEntity, TKey>(
        RelationalEntityPlan<TEntity, TKey> plan,
        IReadOnlyList<TKey> ids)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        if (plan.IdentityRoots.Count != 1 || ids.Count <= 1) return false;
        var keys = new object?[ids.Count];
        for (var i = 0; i < ids.Count; i++)
            keys[i] = plan.Parameter(plan.Commands.Get(ids[i]).Identity.Single());
        return SqlServerJsonSet.Supports(keys);
    }

    public string? FormatIdentitySet<TEntity, TKey>(
        RelationalEntityPlan<TEntity, TKey> plan,
        IReadOnlyList<TKey> ids,
        string prefix,
        SqlParameters parameters)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        if (plan.IdentityRoots.Count != 1 || ids.Count <= 1) return null;
        var keys = new object?[ids.Count];
        for (var i = 0; i < ids.Count; i++)
            keys[i] = plan.Parameter(plan.Commands.Get(ids[i]).Identity.Single());
        if (!SqlServerJsonSet.Supports(keys)) return null;
        var paramIndex = 0;
        var select = SqlServerJsonSet.Select(keys, value =>
        {
            var name = $"{prefix}set_{paramIndex++}";
            parameters.Add(name, value);
            return $"@{name}";
        });
        if (select is null) return null;
        return $"({plan.Dialect.QuoteIdent(plan.IdentityRoots[0])} IN ({select}))";
    }

    public void ValidateRawRead(string sql, bool isPredicateFragment) =>
        RawSql.RequireReadOnlyBatchFence(sql, isPredicateFragment);
}
