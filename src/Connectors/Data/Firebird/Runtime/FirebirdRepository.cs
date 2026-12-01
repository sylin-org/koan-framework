using System.Data.Common;
using FirebirdSql.Data.FirebirdClient;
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

namespace Koan.Data.Connector.Firebird.Runtime;

internal sealed class FirebirdRepository<TEntity, TKey> : RelationalRepositoryBase<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private const string ReadOnlySavepoint = "koan_raw_ro";

    private readonly FirebirdRepositoryOptions _options;
    private readonly RelationalTransactionHub? _transactions;
    private readonly FirebirdRepositoryDialect _dialect;

    public FirebirdRepository(IServiceProvider services, FirebirdRepositoryOptions options)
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
        _dialect = new FirebirdRepositoryDialect(() => CurrentTransactionUnit()?.IsHeld == true);
    }

    protected override string ProviderName => Infrastructure.Constants.Provider;
    protected override IRelationalRepositoryDialect RepositoryDialect => _dialect;
    protected override bool GuardDeletesWithManagedScope => true;

    public override void Describe(ICapabilities capabilities) => FirebirdFeatures.Describe(capabilities);

    /// <summary>
    /// The table as the catalog holds it (DATA-0183), read non-creatingly over the repository's own connection and
    /// transaction rules.
    /// </summary>
    protected override async Task<RelationalTableShape?> DescribeCatalog(
        RelationalEntityPlan<TEntity, TKey> plan,
        CancellationToken ct)
    {
        var firebirdPlan = (FirebirdEntityPlan<TEntity, TKey>)plan;
        using var turn = await EnterTransactionTurn(ct).ConfigureAwait(false);
        return await FirebirdDdlExecutor.For(_options.ConnectionString, firebirdPlan.ShadowColumns, CurrentTransactionUnit())
            .DescribeCatalog(CatalogTable(plan), ct).ConfigureAwait(false);
    }

    protected override RelationalEntityPlan<TEntity, TKey> CreateEntityPlan(MappingPlan mapping) =>
        new FirebirdEntityPlan<TEntity, TKey>(mapping, Scope);

    protected override RelationalUnit? CurrentTransactionUnit() =>
        _transactions?.CurrentUnit(_options.ConnectionString, _options.Source);

    protected override async Task<DbConnection> OpenConnection(CancellationToken ct)
    {
        var connection = new FbConnection(_options.ConnectionString);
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

    // WEB-0074 defense in depth: outside a hold, run inside an explicit read-only snapshot transaction (rolled
    // back on dispose); inside a hold, join the held connection under a savepoint rolled back on dispose plus
    // the read-only batch fence.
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

        var connection = (FbConnection)await OpenConnection(ct).ConfigureAwait(false);
        try
        {
            var transaction = await connection.BeginTransactionAsync(
                new FbTransactionOptions
                {
                    TransactionBehavior = FbTransactionBehavior.Concurrency | FbTransactionBehavior.Read
                },
                ct).ConfigureAwait(false);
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
        var firebirdPlan = (FirebirdEntityPlan<TEntity, TKey>)plan;
        using var turn = await EnterTransactionTurn(ct).ConfigureAwait(false);
        await Schema.EnsureCreatedAsync(
            plan.Mapping,
            FirebirdDdlExecutor.For(_options.ConnectionString, firebirdPlan.ShadowColumns, CurrentTransactionUnit()),
            FirebirdStoreFeatures.Instance,
            SchemaPolicy,
            ct).ConfigureAwait(false);
    }

    protected override async Task<RelationalSchemaValidation> ValidateSchema(
        RelationalEntityPlan<TEntity, TKey> plan,
        CancellationToken ct)
    {
        var firebirdPlan = (FirebirdEntityPlan<TEntity, TKey>)plan;
        using var turn = await EnterTransactionTurn(ct).ConfigureAwait(false);
        var validation = await Schema.ValidateAsync(
            plan.Mapping,
            FirebirdDdlExecutor.For(_options.ConnectionString, firebirdPlan.ShadowColumns, CurrentTransactionUnit()),
            FirebirdStoreFeatures.Instance,
            SchemaPolicy,
            ct).ConfigureAwait(false);

        var multiSegmentFindings = UnsupportedMultiSegmentIndexes(plan.Mapping).ToArray();
        if (multiSegmentFindings.Length == 0) return validation;
        return new RelationalSchemaValidation(
            validation.Plan,
            validation.TableExists,
            validation.Findings.Concat(multiSegmentFindings));
    }

    protected override async Task UpsertCore(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        TEntity model,
        CancellationToken ct)
    {
        var firebirdPlan = (FirebirdEntityPlan<TEntity, TKey>)plan;
        var generated = plan.Mapping.Identity.IsGenerated && EqualityComparer<TKey>.Default.Equals(model.Id, default!);
        var command = generated ? plan.Commands.Insert(model) : plan.Commands.Update(model);
        var insert = BuildInsert(firebirdPlan, command, model, insertOnly: generated);
        if (generated)
        {
            // One statement hands the identity back; Firebird answers RETURNING for singleton writes.
            var identityColumn = FirebirdDialect.Quote(plan.IdentityRoots[0]);
            var rows = await AdoCommands.QueryRowsAsync(
                session.Connection,
                $"{insert.Sql} RETURNING {identityColumn}",
                insert.Parameters,
                session.Transaction,
                ct,
                parameterPrefix: RepositoryDialect.ParameterPrefix,
                stripParameterSigil: RepositoryDialect.StripParameterSigil,
                normalizeValue: RepositoryDialect.NormalizeParameter).ConfigureAwait(false);
            if (rows.Count == 0)
                throw new InvalidOperationException("The Firebird upsert with generated identity returned no identity.");
            plan.AssignGenerated(model, rows[0][plan.IdentityRoots[0]]);
            return;
        }

        if (ManagedFieldWriteScope.Current is { Count: > 0 })
        {
            await using var tx = await BeginOperationTransaction(session, immediate: false, ct).ConfigureAwait(false);
            var work = session.WithTransaction(tx.Transaction);
            await UpsertScoped(work, firebirdPlan, command, insert, model, ct).ConfigureAwait(false);
            await tx.Commit(ct).ConfigureAwait(false);
            return;
        }

        await ExecuteNonQuery(session, insert.Sql, insert.Parameters, ct).ConfigureAwait(false);
    }

    public override async Task<MutationResult<TEntity, TKey>> Insert(TEntity model, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        var plan = (FirebirdEntityPlan<TEntity, TKey>)await BoundPlan(ct).ConfigureAwait(false);
        GuardForeignInsert(plan, model);
        var unassigned = EqualityComparer<TKey>.Default.Equals(model.Id, default!);
        if (unassigned && !plan.Mapping.Identity.IsGenerated)
            throw new NotSupportedException(
                "Firebird insert-only requires a non-default identity unless the mapping declares Generated. " +
                "Assign the entity identity before insertion.");
        SourcePlan.Demand(DataOperationEffect.Write, "insert");
        await Ready(plan, ct).ConfigureAwait(false);
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        if (unassigned)
        {
            var generated = BuildInsert(plan, plan.Commands.Insert(model), model, insertOnly: true);
            var identityColumn = FirebirdDialect.Quote(plan.IdentityRoots[0]);
            var rows = await AdoCommands.QueryRowsAsync(
                session.Connection,
                $"{generated.Sql} RETURNING {identityColumn}",
                generated.Parameters,
                session.Transaction,
                ct,
                parameterPrefix: RepositoryDialect.ParameterPrefix,
                stripParameterSigil: RepositoryDialect.StripParameterSigil,
                normalizeValue: RepositoryDialect.NormalizeParameter).ConfigureAwait(false);
            if (rows.Count == 0)
                throw new InvalidOperationException("Firebird insert did not return its generated identity.");
            plan.AssignGenerated(model, rows[0][plan.IdentityRoots[0]]);
            return new(model.Id, MutationOutcome.Inserted, model, DataCommitOutcome.Committed);
        }

        var write = plan.Commands.Update(model);
        var prepared = BuildInsert(plan, write, model, insertOnly: true);
        try
        {
            var affected = await ExecuteNonQuery(session, prepared.Sql, prepared.Parameters, ct).ConfigureAwait(false);
            if (affected == 1)
                return new(model.Id, MutationOutcome.Inserted, model, DataCommitOutcome.Committed);
            throw new InvalidOperationException(
                $"Firebird insert did not return a single-row mutation receipt ({affected} rows).");
        }
        catch (FbException error) when (FirebirdFailureClassifier.IsDuplicate(error))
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
        var firebirdPlan = (FirebirdEntityPlan<TEntity, TKey>)plan;
        var assignments = new List<string>();
        var parameterIndex = 0;
        foreach (var group in values.GroupBy(static value => value.Binding.PhysicalPath.Name, StringComparer.Ordinal))
        {
            var root = FirebirdDialect.Quote(group.Key);
            var nested = group.Where(static value => value.Binding.PhysicalPath.IsNested).ToArray();
            if (nested.Length == 0)
            {
                var value = group.Single();
                var name = $"{prefix}{parameterIndex++}";
                parameters.Add(name, firebirdPlan.Parameter(value));
                assignments.Add($"{root} = @{name}");
                continue;
            }
            // No JSON functions means no merge-patch: the write replaces the stored document root with
            // the serialized whole the write plan carries.
            var rootParam = $"{prefix}{parameterIndex++}";
            parameters.Add(rootParam, firebirdPlan.NestedRoot(group));
            assignments.Add($"{root} = @{rootParam}");
        }
        // The document mirror: the top-level scalars ride their shadow columns from the same bindings
        // the reads resolve through, so filters, sorts and the document stay byte-identical.
        foreach (var (shadowName, shadowValue) in firebirdPlan.ShadowValues(model))
        {
            var shadow = $"{prefix}shadow_{parameterIndex++}";
            parameters.Add(shadow, shadowValue);
            assignments.Add($"{FirebirdDialect.Quote(shadowName)} = @{shadow}");
        }
        return string.Join(", ", assignments);
    }

    private async Task UpsertScoped(
        RelationalSession session,
        FirebirdEntityPlan<TEntity, TKey> plan,
        RelationalCommandPlan command,
        PreparedWrite insert,
        TEntity model,
        CancellationToken ct)
    {
        var parameters = insert.Parameters;
        var set = BuildUpdateSet(plan, model, command.Values, parameters, "update_");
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
        catch (FbException error) when (FirebirdFailureClassifier.IsDuplicate(error))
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
            $"SELECT 1 FROM {table} WHERE {predicate} FOR UPDATE WITH LOCK",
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

    private static PreparedWrite BuildInsert(
        FirebirdEntityPlan<TEntity, TKey> plan,
        RelationalCommandPlan command,
        TEntity model,
        bool insertOnly)
    {
        var groups = command.Identity.Concat(command.Values)
            .GroupBy(static value => value.Binding.PhysicalPath.Name, StringComparer.Ordinal).ToArray();
        var parameters = new SqlParameters();
        var columns = new List<string>(groups.Length + 4);
        var values = new List<string>(groups.Length + 4);
        for (var index = 0; index < groups.Length; index++)
        {
            var group = groups[index].ToArray();
            var name = $"insert_{index}";
            columns.Add(FirebirdDialect.Quote(group[0].Binding.PhysicalPath.Name));
            parameters.Add(name, group.Any(static value => value.Binding.PhysicalPath.IsNested)
                ? plan.NestedRoot(group)
                : plan.Parameter(group[0]));
            values.Add($"@{name}");
        }
        // The document carries the whole entity; its top-level scalars mirror into their shadow
        // columns from the same bindings the reads resolve through, so a filter comparand, the
        // column and the document are always the same bytes.
        foreach (var (shadowName, shadowValue) in plan.ShadowValues(model))
        {
            var shadow = $"shadow_{columns.Count}";
            columns.Add(FirebirdDialect.Quote(shadowName));
            parameters.Add(shadow, shadowValue);
            values.Add($"@{shadow}");
        }
        // The managed discriminators ride their shadow columns on this store; the document they mirror
        // is stamped with the same values by the root binding's serializer.
        if (ManagedFieldWriteScope.Effective is { Count: > 0 } managed)
        {
            var shadow = 0;
            foreach (var pair in managed)
            {
                var name = $"managed_shadow_{shadow++}";
                columns.Add(FirebirdDialect.Quote(pair.Key));
                parameters.Add(name, ComparableScalarEncoding.EncodeComparand(pair.Value));
                values.Add($"@{name}");
            }
        }

        // Firebird's one-statement upsert. Insert-only and generated-key inserts emit plain INSERT;
        // ordinary upserts match on the identity and update the listed columns — including the shadow
        // mirrors — in one atomic statement.
        var matching = insertOnly
            ? []
            : command.Identity
                .Select(static value => FirebirdDialect.Quote(value.Binding.PhysicalPath.Name))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        var sql = matching.Length == 0
            ? $"INSERT INTO {plan.QualifiedTable} ({string.Join(", ", columns)}) VALUES ({string.Join(", ", values)})"
            : $"UPDATE OR INSERT INTO {plan.QualifiedTable} ({string.Join(", ", columns)}) VALUES ({string.Join(", ", values)}) " +
              $"MATCHING ({string.Join(", ", matching)})";
        return new PreparedWrite(sql, parameters);
    }

    private static IEnumerable<RelationalSchemaFinding> UnsupportedMultiSegmentIndexes(MappingPlan mapping)
    {
        foreach (var index in mapping.Indexes.Where(static idx => !idx.Primary))
        {
            foreach (var binding in index.Bindings)
            {
                if (binding.PhysicalPath.IsNested && binding.PhysicalPath.Segments.Count > 1)
                {
                    yield return new RelationalSchemaFinding(
                        index.Name,
                        RelationalSchemaFindingKind.Drift,
                        $"Index '{index.Name}' references multi-segment path '{binding.PhysicalPath}' " +
                        $"({binding.PhysicalPath.Segments.Count} segments) which has no top-level shadow column on Firebird.",
                        Corrective: true);
                }
            }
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

    private sealed class FirebirdRepositoryDialect(Func<bool> isInHold) : IRelationalRepositoryDialect
    {
        public string FastClearVerb => "DELETE FROM";
        public int MaximumIdentityTerms => Infrastructure.Constants.MaximumParameters;
        public string LimitOne(string sql) => $"{sql} ROWS 1";
        public string PageClause(int offset, int pageSize) => $"ROWS {offset + 1} TO {offset + pageSize}";
        public string FormatOrderTerm(string expr, bool desc) =>
            $"{expr} {(desc ? "DESC NULLS LAST" : "ASC NULLS FIRST")}";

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
