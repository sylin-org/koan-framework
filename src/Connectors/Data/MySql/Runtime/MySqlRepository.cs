using System.Data.Common;
using Koan.Core.Capabilities;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Relational;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Execution;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;
using Koan.Data.Relational.Transactions;
using MySqlConnector;

namespace Koan.Data.Connector.MySql.Runtime;

internal sealed class MySqlRepository<TEntity, TKey> : RelationalRepositoryBase<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private const string ReadOnlySavepoint = "koan_raw_ro";

    private readonly MySqlRepositoryOptions _options;
    private readonly RelationalTransactionHub? _transactions;
    private readonly bool _conditionalReplace;
    private readonly MySqlRepositoryDialect _dialect;

    public MySqlRepository(IServiceProvider services, MySqlRepositoryOptions options)
        : base(services, options.SourcePlan, new RelationalSchemaPolicy
        {
            Ddl = options.DdlPolicy,
            Matching = options.SchemaMatching,
            AllowProductionDdl = options.AllowProductionDdl,
            DefaultSchema = options.Database,
            StorageLifecycle = options.SourcePlan.StorageLifecycle,
            Access = options.SourcePlan.Access
        })
    {
        _options = options;
        _transactions = options.Transactions;
        _conditionalReplace = !new MySqlConnectionStringBuilder(options.ConnectionString).UseAffectedRows;
        _dialect = new MySqlRepositoryDialect(() => CurrentTransactionUnit()?.IsHeld == true);
    }

    protected override string ProviderName => Infrastructure.Constants.Provider;
    protected override IRelationalRepositoryDialect RepositoryDialect => _dialect;
    protected override IRelationalStoreFeatures StoreFeatures => MySqlStoreFeatures.Instance;
    protected override IRelationalFullTextDialect FullTextDialect => MySqlFullTextDialect.Instance;
    protected override bool SupportsConditionalWrite => _conditionalReplace;
    protected override string ConditionalWriteUnsupportedMessage =>
        "MySQL conditional replacement requires UseAffectedRows=false so a matching unchanged row reports success.";
    protected override bool GuardDeletesWithManagedScope => true;

    public override void Describe(ICapabilities capabilities) =>
        MySqlFeatures.Describe(capabilities, _conditionalReplace);

    // MySQL's JSON functions read text columns as well as JSON, so Columns-layout JSON values in text stay queryable (DATA-0183).
    protected override bool JsonTextColumnsQueryable => true;

    /// <summary>
    /// The table as the catalog holds it (DATA-0183), read over the repository's own connection and transaction rules.
    /// </summary>
    protected override async Task<RelationalTableShape?> DescribeCatalog(
        RelationalEntityPlan<TEntity, TKey> plan,
        CancellationToken ct)
    {
        var mysqlPlan = (MySqlEntityPlan<TEntity, TKey>)plan;
        if (CurrentTransactionUnit() is { } unit)
        {
            using var turn = await unit.Enter(ct).ConfigureAwait(false);
            return await new MySqlDdlExecutor(
                    (MySqlConnection)unit.Connection,
                    mysqlPlan.Dialect,
                    (MySqlTransaction)unit.Transaction,
                    plan.Mapping)
                .DescribeCatalog(CatalogTable(plan), ct).ConfigureAwait(false);
        }

        await using var connection = (MySqlConnection)await OpenConnection(ct).ConfigureAwait(false);
        return await new MySqlDdlExecutor(connection, mysqlPlan.Dialect, transaction: null, plan.Mapping)
            .DescribeCatalog(CatalogTable(plan), ct).ConfigureAwait(false);
    }

    protected override RelationalEntityPlan<TEntity, TKey> CreateEntityPlan(MappingPlan mapping) =>
        new MySqlEntityPlan<TEntity, TKey>(mapping, _options, Scope);

    protected override RelationalUnit? CurrentTransactionUnit() =>
        _transactions?.CurrentUnit(_options.ConnectionString, _options.Source);

    protected override async Task<DbConnection> OpenConnection(CancellationToken ct)
    {
        var connection = new MySqlConnection(_options.ConnectionString);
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

    // WEB-0074 defense in depth: outside a hold, run inside an explicit read-only transaction (rolled back on
    // dispose); inside a hold, join the held connection under a savepoint rolled back on dispose plus the
    // read-only batch fence.
    protected override async Task<RelationalSession> OpenReadOnlySession(CancellationToken ct)
    {
        if (CurrentTransactionUnit() is { IsHeld: true } unit)
        {
            var turn = await unit.Enter(ct).ConfigureAwait(false);
            try
            {
                await AdoCommands.ExecuteAsync(
                    unit.Connection,
                    RepositoryDialect.SavepointSql(ReadOnlySavepoint),
                    parameters: null,
                    unit.Transaction,
                    ct).ConfigureAwait(false);
                return new RelationalSession(
                    unit.Connection,
                    unit.Transaction,
                    ownedConnection: false,
                    inCallerTransaction: true,
                    ownedTransaction: false,
                    turn: turn,
                    onDisposeAsync: () => RollbackReadOnlySavepoint(unit));
            }
            catch
            {
                turn.Dispose();
                throw;
            }
        }

        var connection = (MySqlConnection)await OpenConnection(ct).ConfigureAwait(false);
        try
        {
            await AdoCommands.ExecuteAsync(
                connection,
                "SET TRANSACTION READ ONLY",
                parameters: null,
                tx: null,
                ct).ConfigureAwait(false);
            var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            return new RelationalSession(
                connection,
                transaction,
                ownedConnection: true,
                inCallerTransaction: false,
                ownedTransaction: true,
                onDisposeAsync: () => RollbackOwnedTransaction(transaction));
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    protected override async Task Provision(RelationalEntityPlan<TEntity, TKey> plan, CancellationToken ct)
    {
        var mysqlPlan = (MySqlEntityPlan<TEntity, TKey>)plan;
        if (CurrentTransactionUnit() is { } unit)
        {
            using var turn = await unit.Enter(ct).ConfigureAwait(false);
            await Schema.EnsureCreatedAsync(
                plan.Mapping,
                new MySqlDdlExecutor((MySqlConnection)unit.Connection, mysqlPlan.Dialect, (MySqlTransaction)unit.Transaction, plan.Mapping),
                MySqlStoreFeatures.Instance,
                SchemaPolicy,
                ct).ConfigureAwait(false);
            return;
        }

        await using var connection = await OpenOrCreate(ct).ConfigureAwait(false);
        await Schema.EnsureCreatedAsync(
            plan.Mapping,
            new MySqlDdlExecutor(connection, mysqlPlan.Dialect, transaction: null, plan.Mapping),
            MySqlStoreFeatures.Instance,
            SchemaPolicy,
            ct).ConfigureAwait(false);
    }

    protected override async Task<RelationalSchemaValidation> ValidateSchema(
        RelationalEntityPlan<TEntity, TKey> plan,
        CancellationToken ct)
    {
        var mysqlPlan = (MySqlEntityPlan<TEntity, TKey>)plan;
        if (CurrentTransactionUnit() is { } unit)
        {
            using var turn = await unit.Enter(ct).ConfigureAwait(false);
            return await Schema.ValidateAsync(
                plan.Mapping,
                new MySqlDdlExecutor((MySqlConnection)unit.Connection, mysqlPlan.Dialect, (MySqlTransaction)unit.Transaction, plan.Mapping),
                MySqlStoreFeatures.Instance,
                SchemaPolicy,
                ct).ConfigureAwait(false);
        }

        await using var connection = (MySqlConnection)await OpenConnection(ct).ConfigureAwait(false);
        return await Schema.ValidateAsync(
            plan.Mapping,
            new MySqlDdlExecutor(connection, mysqlPlan.Dialect, transaction: null, plan.Mapping),
            MySqlStoreFeatures.Instance,
            SchemaPolicy,
            ct).ConfigureAwait(false);
    }

    protected override Task<bool> HasLexicalIndexCore(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct)
    {
        var mysqlPlan = (MySqlEntityPlan<TEntity, TKey>)plan;
        return new MySqlDdlExecutor(
                (MySqlConnection)session.Connection,
                mysqlPlan.Dialect,
                (MySqlTransaction?)session.Transaction,
                plan.Mapping)
            .HasLexicalIndex(table, lexical, ct);
    }

    protected override async Task UpsertCore(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        TEntity model,
        CancellationToken ct)
    {
        var mysqlPlan = (MySqlEntityPlan<TEntity, TKey>)plan;
        var generated = plan.Mapping.Identity.IsGenerated && EqualityComparer<TKey>.Default.Equals(model.Id, default!);
        var command = generated ? plan.Commands.Insert(model) : plan.Commands.Update(model);
        var insert = BuildInsert(mysqlPlan, command);
        if (generated)
        {
            await ExecuteNonQuery(session, insert.Sql, insert.Parameters, ct).ConfigureAwait(false);
            var key = await ExecuteScalar(session, "SELECT LAST_INSERT_ID()", parameters: null, ct).ConfigureAwait(false);
            plan.AssignGenerated(model, key);
            return;
        }

        if (ManagedFieldWriteScope.Current is { Count: > 0 })
        {
            await using var tx = await BeginOperationTransaction(session, immediate: false, ct).ConfigureAwait(false);
            var work = session.WithTransaction(tx.Transaction);
            await UpsertScoped(work, mysqlPlan, command, insert, ct).ConfigureAwait(false);
            await tx.Commit(ct).ConfigureAwait(false);
            return;
        }

        var parameters = insert.Parameters;
        var assignments = BuildUpdateSet(plan, model, command.Values, parameters, "update_");
        if (assignments.Length == 0)
        {
            var identity = MySqlDialect.Quote(plan.IdentityRoots[0]);
            assignments = $"{identity} = {identity}";
        }
        await ExecuteNonQuery(
            session,
            $"{insert.Sql} ON DUPLICATE KEY UPDATE {assignments}",
            parameters,
            ct).ConfigureAwait(false);
    }

    public override async Task<MutationResult<TEntity, TKey>> Insert(TEntity model, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        var plan = (MySqlEntityPlan<TEntity, TKey>)await BoundPlan(ct).ConfigureAwait(false);
        GuardForeignInsert(plan, model);
        var unassigned = EqualityComparer<TKey>.Default.Equals(model.Id, default!);
        if (unassigned && !plan.Mapping.Identity.IsGenerated)
            throw new NotSupportedException(
                "MySQL insert-only requires a non-default identity unless the mapping declares Generated. " +
                "Assign the entity identity before insertion.");
        SourcePlan.Demand(DataOperationEffect.Write, "insert");
        await Ready(plan, ct).ConfigureAwait(false);
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        if (unassigned)
        {
            var generated = BuildInsert(plan, plan.Commands.Insert(model));
            await ExecuteNonQuery(session, generated.Sql, generated.Parameters, ct).ConfigureAwait(false);
            var key = await ExecuteScalar(session, "SELECT LAST_INSERT_ID()", parameters: null, ct).ConfigureAwait(false);
            if (key is null or DBNull)
                throw new InvalidOperationException("MySQL insert did not return its generated identity.");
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
                $"MySQL insert did not return a single-row mutation receipt ({affected} rows).");
        }
        catch (MySqlException error) when (MySqlFailureClassifier.IsDuplicate(error.Number))
        {
            if (await IdentityExists(session, plan, write.Identity, ct).ConfigureAwait(false))
                return new(model.Id, MutationOutcome.Conflict, null, DataCommitOutcome.NotCommitted);
            throw;
        }
    }

    protected override string BuildUpdateSet(
        RelationalEntityPlan<TEntity, TKey> plan,
        TEntity model,
        IReadOnlyList<RelationalValue> values,
        SqlParameters parameters,
        string prefix)
    {
        var mysqlPlan = (MySqlEntityPlan<TEntity, TKey>)plan;
        var assignments = new List<string>();
        var parameterIndex = 0;
        foreach (var group in values.GroupBy(static value => value.Binding.PhysicalPath.Name, StringComparer.Ordinal))
        {
            var root = MySqlDialect.Quote(group.Key);
            var nested = group.Where(static value => value.Binding.PhysicalPath.IsNested).ToArray();
            if (nested.Length == 0)
            {
                var value = group.Single();
                var name = $"{prefix}{parameterIndex++}";
                parameters.Add(name, mysqlPlan.Parameter(value));
                assignments.Add($"{root} = @{name}");
                continue;
            }
            var expression = $"COALESCE({root}, JSON_OBJECT())";
            foreach (var value in nested)
            {
                var name = $"{prefix}{parameterIndex++}";
                parameters.Add(name, mysqlPlan.JsonParameter(value));
                var path = RelationalJsonPath.Literal(value.Binding.PhysicalPath.Segments, backslashEscapes: true);
                expression = $"JSON_SET({expression}, {path}, CAST(@{name} AS JSON))";
            }
            assignments.Add($"{root} = {expression}");
        }
        return string.Join(", ", assignments);
    }

    private async Task UpsertScoped(
        RelationalSession session,
        MySqlEntityPlan<TEntity, TKey> plan,
        RelationalCommandPlan command,
        PreparedWrite insert,
        CancellationToken ct)
    {
        var parameters = insert.Parameters;
        var set = BuildUpdateSet(plan, null!, command.Values, parameters, "update_");
        var identity = BuildIdentityPredicate(plan, command.Identity, "key_", parameters);
        var managed = BuildManagedGuard(plan, parameters);
        var scoped = $"{identity} AND {managed}";
        if (set.Length > 0)
            await ExecuteNonQuery(session, $"UPDATE {plan.QualifiedTable} SET {set} WHERE {scoped}", parameters, ct)
                .ConfigureAwait(false);
        if (await Exists(session, plan.QualifiedTable, scoped, parameters, ct).ConfigureAwait(false)) return;
        if (await Exists(session, plan.QualifiedTable, identity, parameters, ct).ConfigureAwait(false))
            throw new InvalidOperationException("The write was rejected as a cross-scope write.");
        try
        {
            await ExecuteNonQuery(session, insert.Sql, parameters, ct).ConfigureAwait(false);
        }
        catch (MySqlException error) when (MySqlFailureClassifier.IsDuplicate(error.Number))
        {
            if (await Exists(session, plan.QualifiedTable, scoped, parameters, ct).ConfigureAwait(false))
            {
                if (set.Length > 0)
                    await ExecuteNonQuery(session, $"UPDATE {plan.QualifiedTable} SET {set} WHERE {scoped}", parameters, ct)
                        .ConfigureAwait(false);
                return;
            }
            if (await Exists(session, plan.QualifiedTable, identity, parameters, ct).ConfigureAwait(false))
                throw new InvalidOperationException("The write was rejected as a cross-scope write.", error);
            throw;
        }
    }

    private async Task<bool> Exists(
        RelationalSession session,
        string table,
        string predicate,
        SqlParameters parameters,
        CancellationToken ct) =>
        await ExecuteScalarInt64(
            session,
            $"SELECT 1 FROM {table} WHERE {predicate} LIMIT 1 FOR UPDATE",
            parameters,
            ct).ConfigureAwait(false) == 1;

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
            RepositoryDialect.LimitOne($"SELECT 1 FROM {plan.QualifiedTable} WHERE {predicate}"),
            parameters,
            ct).ConfigureAwait(false);
        return found is not null and not DBNull;
    }

    private static PreparedWrite BuildInsert(MySqlEntityPlan<TEntity, TKey> plan, RelationalCommandPlan command)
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
            columns.Add(MySqlDialect.Quote(group[0].Binding.PhysicalPath.Name));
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
    // lifecycle creates it before the first schema DDL, so a fresh zero-configuration server
    // provisions instead of failing (ER_BAD_DB_ERROR).
    private async Task<MySqlConnection> OpenOrCreate(CancellationToken ct)
    {
        try
        {
            return (MySqlConnection)await OpenConnection(ct).ConfigureAwait(false);
        }
        catch (MySqlException error) when (error.Number == 1049)
        {
            var builder = new MySqlConnectionStringBuilder(_options.ConnectionString);
            var database = builder.Database;
            builder.Database = null;
            await using var maintenance = new MySqlConnection(builder.ConnectionString);
            await maintenance.OpenAsync(ct).ConfigureAwait(false);
            await using var create = new MySqlCommand(
                $"CREATE DATABASE IF NOT EXISTS `{database.Replace("`", "``")}`", maintenance);
            await create.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            return (MySqlConnection)await OpenConnection(ct).ConfigureAwait(false);
        }
    }

    private async ValueTask RollbackReadOnlySavepoint(RelationalUnit unit)
    {
        try
        {
            await AdoCommands.ExecuteAsync(
                unit.Connection,
                RepositoryDialect.RollbackSavepointSql(ReadOnlySavepoint),
                parameters: null,
                unit.Transaction,
                CancellationToken.None).ConfigureAwait(false);
            if (RepositoryDialect.ReleaseSavepointSql(ReadOnlySavepoint) is { } releaseSql)
            {
                await AdoCommands.ExecuteAsync(
                    unit.Connection,
                    releaseSql,
                    parameters: null,
                    unit.Transaction,
                    CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (DbException)
        {
        }
    }

    private static async ValueTask RollbackOwnedTransaction(DbTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (DbException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private sealed record PreparedWrite(string Sql, SqlParameters Parameters);

    private sealed class MySqlRepositoryDialect(Func<bool> isInHold) : IRelationalRepositoryDialect
    {
        public string FastClearVerb => "TRUNCATE TABLE";
        public int MaximumIdentityTerms => Infrastructure.Constants.MaximumParameters;

        public string FormatWhereClause(string whereSql) =>
            whereSql.Replace(" ESCAPE '\\'", " ESCAPE '\\\\'", StringComparison.Ordinal);

        public void ValidateRawRead(string sql, bool isPredicateFragment)
        {
            if (isInHold())
            {
                RawSql.RequireReadOnlyBatchFence(sql, isPredicateFragment);
                return;
            }
            RawSql.RequireSingleStatement(sql);
            if (isPredicateFragment) RawSql.RequireBalancedParentheses(sql);
        }
    }
}
