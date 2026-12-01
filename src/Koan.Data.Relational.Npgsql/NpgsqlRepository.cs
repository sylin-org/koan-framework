using System.Data.Common;
using Koan.Core.Capabilities;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Core.Configuration;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Execution;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Npgsql.Runtime;
using Koan.Data.Relational.Orchestration;
using Koan.Data.Relational.Transactions;
using Npgsql;

namespace Koan.Data.Relational.Npgsql;

public sealed partial class NpgsqlRepository<TEntity, TKey> :
    RelationalRepositoryBase<TEntity, TKey>,
    IMutationOutcomeRepository<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private const int MaximumIdentityParameters = 30_000;
    private static readonly NpgsqlDialect DdlDialect = new();

    private readonly NpgsqlRepositoryOptions _options;
    private readonly INamingProvider? _namingProvider;
    private readonly RelationalTransactionHub? _transactions;
    private readonly IRelationalStoreFeatures _features;
    private readonly NpgsqlRepositoryDialect _repositoryDialect;

    public NpgsqlRepository(IServiceProvider services, NpgsqlRepositoryOptions options, IStorageNameResolver resolver)
        : this(services, options, resolver, null, null)
    {
    }

    public NpgsqlRepository(
        IServiceProvider services,
        NpgsqlRepositoryOptions options,
        IStorageNameResolver resolver,
        INamingProvider? namingProvider)
        : this(services, options, resolver, namingProvider, null)
    {
    }

    public NpgsqlRepository(
        IServiceProvider services,
        NpgsqlRepositoryOptions options,
        IStorageNameResolver resolver,
        INamingProvider? namingProvider,
        RelationalTransactionHub? transactions)
        : base(
            services,
            options.SourcePlan,
            new RelationalSchemaPolicy
            {
                Ddl = options.DdlPolicy,
                Matching = options.SchemaMatching,
                AllowProductionDdl = options.AllowProductionDdl,
                DefaultSchema = options.SearchPath,
                StorageLifecycle = options.SourcePlan.StorageLifecycle,
                Access = options.SourcePlan.Access
            })
    {
        _options = options;
        _namingProvider = namingProvider;
        _transactions = transactions;
        _features = new NpgsqlStoreFeatures(options.ProviderName, options.SupportsLexicalIndex);
        _repositoryDialect = new NpgsqlRepositoryDialect(() => CurrentTransactionUnit() is not null);
        _ = resolver;
    }

    protected override string ProviderName => _options.ProviderName;
    protected override IRelationalRepositoryDialect RepositoryDialect => _repositoryDialect;
    protected override IRelationalStoreFeatures StoreFeatures => _features;
    protected override IRelationalFullTextDialect? FullTextDialect =>
        _options.SupportsLexicalIndex ? NpgsqlFullTextDialect.Instance : null;

    public override void Describe(ICapabilities capabilities) =>
        NpgsqlFeatures.Describe(capabilities, _features.SupportsLexicalIndex, _options.SupportsHeldTransaction);

    /// <summary>
    /// The table as the catalog holds it (DATA-0183), read over a non-creating connection on the repository's own
    /// session rules.
    /// </summary>
    protected override async Task<RelationalTableShape?> DescribeCatalog(
        RelationalEntityPlan<TEntity, TKey> plan,
        CancellationToken ct)
    {
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        return await Ddl((NpgsqlConnection)session.Connection, (NpgsqlTransaction?)session.Transaction)
            .DescribeCatalog(CatalogTable(plan), ct).ConfigureAwait(false);
    }

    protected override string ResolveTableName() => _namingProvider is null
        ? AdapterNaming.GetOrCompute<TEntity, TKey>(Services)
        : _namingProvider.ResolveStorage(typeof(TEntity), EntityContext.Current?.Partition, Services);

    protected override RelationalEntityPlan<TEntity, TKey> CreateEntityPlan(MappingPlan mapping) =>
        new NpgsqlEntityPlan<TEntity, TKey>(mapping, _options, Scope);

    protected override RelationalUnit? CurrentTransactionUnit() =>
        _transactions?.CurrentUnit(_options.ConnectionString, _options.Source);

    protected override async Task<DbConnection> OpenConnection(CancellationToken ct) =>
        await OpenNpgsql(ct).ConfigureAwait(false);

    /// <summary>
    /// Opens a read-only fenced session (WEB-0074). Outside an ambient unit, runs inside a transaction marked
    /// <c>SET TRANSACTION READ ONLY</c> that rolls back on dispose; inside an ambient RW unit, runs under a savepoint
    /// pre-checked with <see cref="RawSql.RequireReadOnlyBatchFence"/> and rolled back to that savepoint on dispose.
    /// </summary>
    protected override async Task<RelationalSession> OpenReadOnlySession(CancellationToken ct)
    {
        if (CurrentTransactionUnit() is { } unit)
        {
            var turn = await unit.Enter(ct).ConfigureAwait(false);
            try
            {
                const string savepoint = "koan_raw_ro";
                await AdoCommands.ExecuteAsync(
                    unit.Connection,
                    RepositoryDialect.SavepointSql(savepoint),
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
                    onDisposeAsync: async () =>
                    {
                        try
                        {
                            await AdoCommands.ExecuteAsync(
                                unit.Connection,
                                RepositoryDialect.RollbackSavepointSql(savepoint),
                                parameters: null,
                                unit.Transaction,
                                CancellationToken.None).ConfigureAwait(false);
                            if (RepositoryDialect.ReleaseSavepointSql(savepoint) is { } releaseSql)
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

        var connection = await OpenNpgsql(ct).ConfigureAwait(false);
        NpgsqlTransaction? transaction = null;
        try
        {
            transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
            await AdoCommands.ExecuteAsync(
                connection,
                "SET TRANSACTION READ ONLY",
                parameters: null,
                transaction,
                ct).ConfigureAwait(false);
            return new RelationalSession(
                connection,
                transaction,
                ownedConnection: true,
                inCallerTransaction: false,
                ownedTransaction: true);
        }
        catch
        {
            if (transaction is not null) await transaction.DisposeAsync().ConfigureAwait(false);
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Inserts only when the identity is free (NK-057). The conflict target is the identity itself, so a collision on
    /// the key writes nothing and returns no row, while any other constraint still fails. Zero rows is reported as a
    /// collision only after the key is seen to exist; a trigger that swallowed the insert is a failure, not a conflict.
    /// </summary>
    public override async Task<MutationResult<TEntity, TKey>> Insert(TEntity model, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        var plan = (NpgsqlEntityPlan<TEntity, TKey>)await BoundPlan(ct).ConfigureAwait(false);
        GuardForeignInsert(plan, model);
        var unassigned = EqualityComparer<TKey>.Default.Equals(model.Id, default!);
        if (unassigned && !plan.Mapping.Identity.IsGenerated)
            throw new NotSupportedException(
                $"{_options.ProviderName} insert-only requires a non-default identity unless the mapping declares Generated. " +
                "Assign the entity identity before insertion.");
        SourcePlan.Demand(DataOperationEffect.Write, "insert");
        await Ready(plan, ct).ConfigureAwait(false);
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        if (unassigned)
        {
            var generated = BuildInsert(plan, plan.Commands.Insert(model), includeConflict: false);
            var key = await ExecuteScalar(
                session,
                generated.Sql + $" RETURNING {NpgsqlDialect.Quote(plan.IdentityRoots.Single())}",
                generated.Parameters,
                ct).ConfigureAwait(false);
            if (key is null or DBNull)
                throw new InvalidOperationException($"{_options.ProviderName} insert did not return its generated identity.");
            plan.AssignGenerated(model, key);
            return new(model.Id, MutationOutcome.Inserted, model, DataCommitOutcome.Committed);
        }

        var write = plan.Commands.Update(model);
        var prepared = BuildInsert(plan, write, includeConflict: false);
        var keys = string.Join(", ", write.Identity.Select(value => NpgsqlDialect.Quote(value.Binding.PhysicalPath.Name)));
        var affected = await ExecuteNonQuery(
            session,
            prepared.Sql + $" ON CONFLICT ({keys}) DO NOTHING",
            prepared.Parameters,
            ct).ConfigureAwait(false);
        if (affected == 1) return new(model.Id, MutationOutcome.Inserted, model, DataCommitOutcome.Committed);
        if (affected == 0 && await IdentityExists(session, plan, write.Identity, ct).ConfigureAwait(false))
            return new(model.Id, MutationOutcome.Conflict, null, DataCommitOutcome.NotCommitted);
        throw new InvalidOperationException(
            $"{_options.ProviderName} insert did not return a single-row mutation receipt ({affected} rows) and the identity is absent.");
    }

    public async Task<MutationResult<TEntity, TKey>> UpsertWithOutcome(TEntity model, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        var plan = (NpgsqlEntityPlan<TEntity, TKey>)await BoundPlan(ct).ConfigureAwait(false);
        await Ready(plan, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, "upsert with outcome");
        if (SaveUpdatesInPlace(plan, model))
        {
            await using var s = await OpenSession(ct).ConfigureAwait(false);
            await UpdateInPlace(s, plan, model, ct).ConfigureAwait(false);
            return new(model.Id, MutationOutcome.Updated, model, DataCommitOutcome.Committed);
        }
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        var generated = plan.Mapping.Identity.IsGenerated && EqualityComparer<TKey>.Default.Equals(model.Id, default!);
        if (generated)
        {
            await UpsertCore(session, plan, model, ct).ConfigureAwait(false);
            return new(model.Id, MutationOutcome.Inserted, model, DataCommitOutcome.Committed);
        }

        if (_options.SupportsXmax)
        {
            var command = plan.Commands.Update(model);
            var prepared = BuildInsert(plan, command, includeConflict: true, forceDoUpdate: true);
            var inserted = await ExecuteScalar(
                session,
                prepared.Sql + " RETURNING (xmax = 0)",
                prepared.Parameters,
                ct).ConfigureAwait(false);
            if (inserted is bool wasInserted)
                return new(
                    model.Id,
                    wasInserted ? MutationOutcome.Inserted : MutationOutcome.Updated,
                    model,
                    DataCommitOutcome.Committed);
            if (ManagedFieldWriteScope.Current is { Count: > 0 })
                throw new InvalidOperationException("The write was rejected as a cross-scope write.");
            throw new InvalidOperationException(
                $"{_options.ProviderName} upsert with outcome did not return a mutation receipt.");
        }

        await using var tx = await BeginOperationTransaction(session, immediate: false, ct).ConfigureAwait(false);
        var work = session.WithTransaction(tx.Transaction);
        var existed = await IdentityExists(work, plan, plan.Commands.Get(model.Id).Identity, ct).ConfigureAwait(false);
        await UpsertCore(work, plan, model, ct).ConfigureAwait(false);
        await tx.Commit(ct).ConfigureAwait(false);
        return new(model.Id, existed ? MutationOutcome.Updated : MutationOutcome.Inserted, model, DataCommitOutcome.Committed);
    }

    protected override async Task UpsertCore(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        TEntity model,
        CancellationToken ct)
    {
        var npgsqlPlan = (NpgsqlEntityPlan<TEntity, TKey>)plan;
        var generated = npgsqlPlan.Mapping.Identity.IsGenerated &&
                        EqualityComparer<TKey>.Default.Equals(model.Id, default!);
        var command = generated ? npgsqlPlan.Commands.Insert(model) : npgsqlPlan.Commands.Update(model);
        var prepared = BuildInsert(npgsqlPlan, command, includeConflict: !generated);
        if (generated)
        {
            var key = await ExecuteScalar(
                session,
                prepared.Sql + $" RETURNING {NpgsqlDialect.Quote(npgsqlPlan.IdentityRoots.Single())}",
                prepared.Parameters,
                ct).ConfigureAwait(false);
            npgsqlPlan.AssignGenerated(model, key);
            return;
        }

        var affected = await ExecuteNonQuery(session, prepared.Sql, prepared.Parameters, ct).ConfigureAwait(false);
        if (affected == 0 && ManagedFieldWriteScope.Current is { Count: > 0 })
            throw new InvalidOperationException("The write was rejected as a cross-scope write.");
    }

    protected override string BuildUpdateSet(
        RelationalEntityPlan<TEntity, TKey> plan,
        TEntity model,
        IReadOnlyList<RelationalValue> values,
        SqlParameters parameters,
        string prefix) =>
        BuildUpdateSet((NpgsqlEntityPlan<TEntity, TKey>)plan, values, parameters, prefix, qualifyReadRoots: false);

    protected override async Task Provision(RelationalEntityPlan<TEntity, TKey> plan, CancellationToken ct)
    {
        if (CurrentTransactionUnit() is { } unit)
        {
            using var turn = await unit.Enter(ct).ConfigureAwait(false);
            await Schema.EnsureCreatedAsync(
                plan.Mapping,
                Ddl((NpgsqlConnection)unit.Connection, (NpgsqlTransaction)unit.Transaction),
                _features,
                SchemaPolicy,
                ct).ConfigureAwait(false);
            return;
        }

        await using var connection = await OpenOrCreate(ct).ConfigureAwait(false);
        await Schema.EnsureCreatedAsync(
            plan.Mapping,
            Ddl(connection, transaction: null),
            _features,
            SchemaPolicy,
            ct).ConfigureAwait(false);
    }

    protected override async Task<RelationalSchemaValidation> ValidateSchema(
        RelationalEntityPlan<TEntity, TKey> plan,
        CancellationToken ct)
    {
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        return await Schema.ValidateAsync(
            plan.Mapping,
            Ddl((NpgsqlConnection)session.Connection, (NpgsqlTransaction?)session.Transaction),
            _features,
            SchemaPolicy,
            ct).ConfigureAwait(false);
    }

    protected override Task<bool> HasLexicalIndexCore(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct) =>
        Ddl((NpgsqlConnection)session.Connection, (NpgsqlTransaction?)session.Transaction)
            .HasLexicalIndex(table, lexical, ct);

    // An ambient partition names a different table of the same entity, so a declared index name is qualified for it.
    private NpgsqlDdlExecutor Ddl(NpgsqlConnection connection, NpgsqlTransaction? transaction = null) => new(
        connection,
        DdlDialect,
        _options.IndexNamesAreSchemaWide,
        partitioned: !string.IsNullOrWhiteSpace(EntityContext.Current?.Partition),
        transaction: transaction);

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
            $"SELECT 1 FROM {plan.QualifiedTable} WHERE {predicate} LIMIT 1",
            parameters,
            ct).ConfigureAwait(false);
        return found is not null and not DBNull;
    }

    private PreparedWrite BuildInsert(
        NpgsqlEntityPlan<TEntity, TKey> plan,
        RelationalCommandPlan command,
        bool includeConflict,
        bool forceDoUpdate = false)
    {
        var all = command.Identity.Concat(command.Values).ToArray();
        var groups = all.GroupBy(static value => value.Binding.PhysicalPath.Name, StringComparer.Ordinal).ToArray();
        var parameters = new SqlParameters();
        var columns = new List<string>(groups.Length);
        var values = new List<string>(groups.Length);
        for (var index = 0; index < groups.Length; index++)
        {
            var group = groups[index].ToArray();
            var name = $"insert_{index}";
            columns.Add(NpgsqlDialect.Quote(group[0].Binding.PhysicalPath.Name));
            if (group.Any(static value => value.Binding.PhysicalPath.IsNested))
            {
                parameters.Add(name, plan.NestedRoot(group));
                values.Add($"CAST(@{name} AS jsonb)");
            }
            else
            {
                parameters.Add(name, plan.Parameter(group[0]));
                values.Add(plan.IsStructuredRoot(group[0].Binding.PhysicalPath.Name)
                    ? $"CAST(@{name} AS jsonb)"
                    : $"@{name}");
            }
        }
        var sql = $"INSERT INTO {plan.QualifiedTable} ({string.Join(", ", columns)}) VALUES ({string.Join(", ", values)})";
        if (!includeConflict) return new PreparedWrite(sql, parameters);

        var keys = string.Join(", ", command.Identity.Select(value => NpgsqlDialect.Quote(value.Binding.PhysicalPath.Name)));
        var update = BuildUpdateSet(plan, command.Values, parameters, "update_", qualifyReadRoots: true);
        if (string.IsNullOrWhiteSpace(update) && forceDoUpdate)
        {
            var firstKey = NpgsqlDialect.Quote(command.Identity[0].Binding.PhysicalPath.Name);
            update = $"{firstKey} = EXCLUDED.{firstKey}";
        }
        sql += string.IsNullOrWhiteSpace(update)
            ? $" ON CONFLICT ({keys}) DO NOTHING"
            : $" ON CONFLICT ({keys}) DO UPDATE SET {update}";

        var managedGuard = BuildManagedGuard(
            plan,
            parameters,
            (key, type) => plan.ManagedPath(key, type, qualify: true));
        if (managedGuard.Length > 0)
            sql += $" WHERE {managedGuard}";

        return new PreparedWrite(sql, parameters);
    }

    private static string BuildUpdateSet(
        NpgsqlEntityPlan<TEntity, TKey> plan,
        IReadOnlyList<RelationalValue> values,
        SqlParameters parameters,
        string prefix,
        bool qualifyReadRoots)
    {
        var assignments = new List<string>();
        var parameterIndex = 0;
        foreach (var group in values.GroupBy(static value => value.Binding.PhysicalPath.Name, StringComparer.Ordinal))
        {
            var root = NpgsqlDialect.Quote(group.Key);
            var readRoot = qualifyReadRoots ? $"{plan.QualifiedTable}.{root}" : root;
            var nested = group.Where(static value => value.Binding.PhysicalPath.IsNested).ToArray();
            if (nested.Length == 0)
            {
                var value = group.Single();
                var name = $"{prefix}{parameterIndex++}";
                parameters.Add(name, plan.Parameter(value));
                assignments.Add($"{root} = " + (plan.IsStructuredRoot(group.Key) ? $"CAST(@{name} AS jsonb)" : $"@{name}"));
                continue;
            }
            var expression = $"COALESCE({readRoot}, '{{}}'::jsonb)";
            foreach (var value in nested)
            {
                var name = $"{prefix}{parameterIndex++}";
                parameters.Add(name, plan.JsonParameter(value));
                var path = "'{" + string.Join(',', value.Binding.PhysicalPath.Segments.Select(NpgsqlDialect.EscapePath)) + "}'";
                expression = $"jsonb_set({expression}, {path}, CAST(@{name} AS jsonb), true)";
            }
            assignments.Add($"{root} = {expression}");
        }
        return string.Join(", ", assignments);
    }

    private static string QuoteIdentifier(string identifier) =>
        '"' + identifier.Replace("\"", "\"\"") + '"';

    // The server answered and the credentials work; the Koan database does not exist yet. Managed
    // lifecycle creates it against the server's always-present maintenance database before the
    // first schema DDL, so a fresh zero-configuration server provisions instead of failing.
    private async Task<NpgsqlConnection> OpenOrCreate(CancellationToken ct)
    {
        try
        {
            return await OpenNpgsql(ct).ConfigureAwait(false);
        }
        catch (PostgresException error) when (error.SqlState == "3D000")
        {
            var builder = new NpgsqlConnectionStringBuilder(_options.ConnectionString);
            var database = builder.Database;
            if (string.IsNullOrWhiteSpace(database))
                throw new InvalidOperationException(
                    "PostgreSQL reported a missing database, but no database name is configured. Set Database in the source connection string before automatic provisioning.", error);
            builder.Database = "postgres";
            await using var maintenance = new NpgsqlConnection(builder.ConnectionString);
            await maintenance.OpenAsync(ct).ConfigureAwait(false);
            await using var check = new NpgsqlCommand(
                "SELECT 1 FROM pg_database WHERE datname = $1", maintenance)
            { Parameters = { new NpgsqlParameter { Value = database } } };
            if (await check.ExecuteScalarAsync(ct).ConfigureAwait(false) is null)
            {
                try
                {
                    await using var create = new NpgsqlCommand(
                        $"CREATE DATABASE {QuoteIdentifier(database)}", maintenance);
                    await create.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
                catch (PostgresException race) when (race.SqlState == "42P04")
                {
                    // Another provisioner created it concurrently.
                }
            }
            return await OpenNpgsql(ct).ConfigureAwait(false);
        }
    }

    private async Task<NpgsqlConnection> OpenNpgsql(CancellationToken ct)
    {
        var connection = new NpgsqlConnection(_options.ConnectionString);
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

    private sealed class NpgsqlRepositoryDialect(Func<bool> hasAmbientUnit) : IRelationalRepositoryDialect
    {
        public string FastClearVerb => "TRUNCATE TABLE";
        public int MaximumIdentityTerms => MaximumIdentityParameters;

        public string FormatOrderTerm(string expr, bool desc) =>
            desc ? $"{expr} DESC NULLS LAST" : $"{expr} ASC NULLS FIRST";

        public bool CanBindUnboundedIdentitySet<TEnt, TK>(
            RelationalEntityPlan<TEnt, TK> plan,
            IReadOnlyList<TK> ids)
            where TEnt : class, IEntity<TK>
            where TK : notnull => IdentityArray(plan, ids) is not null;

        public string? FormatIdentitySet<TEnt, TK>(
            RelationalEntityPlan<TEnt, TK> plan,
            IReadOnlyList<TK> ids,
            string prefix,
            SqlParameters parameters)
            where TEnt : class, IEntity<TK>
            where TK : notnull
        {
            if (IdentityArray(plan, ids) is not { } array) return null;
            parameters.Add($"{prefix}ids", new SqlArrayParameter(array));
            return $"({NpgsqlDialect.Quote(plan.IdentityRoots[0])} = ANY(@{prefix}ids))";
        }

        public void ValidateRawRead(string sql, bool isPredicateFragment)
        {
            if (hasAmbientUnit())
            {
                RawSql.RequireReadOnlyBatchFence(sql, isPredicateFragment);
                return;
            }

            RawSql.RequireSingleStatement(sql);
            if (isPredicateFragment)
                RawSql.RequireBalancedParentheses(sql);
        }

        private static Array? IdentityArray<TEnt, TK>(
            RelationalEntityPlan<TEnt, TK> plan,
            IReadOnlyList<TK> ids)
            where TEnt : class, IEntity<TK>
            where TK : notnull
        {
            if (plan.IdentityRoots.Count != 1) return null;
            var keys = new object?[ids.Count];
            for (var index = 0; index < ids.Count; index++)
                keys[index] = plan.Commands.Get(ids[index]).Identity.Single().Value;
            return NpgsqlDialect.TypedArray(keys);
        }
    }
}
