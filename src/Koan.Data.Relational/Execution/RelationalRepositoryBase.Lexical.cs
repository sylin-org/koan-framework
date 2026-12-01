using System.Collections.Concurrent;
using System.Globalization;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Relational.Execution;

public abstract partial class RelationalRepositoryBase<TEntity, TKey>
{
    // The tables (one per partition) whose lexical index this repository has seen the store hold; a search or a
    // rebuild asks the catalog once and never again after the first success (unless an ambient unit rolls back).
    private readonly ConcurrentDictionary<string, byte> _lexicalHeld = new(StringComparer.Ordinal);

    protected virtual IRelationalFullTextDialect? FullTextDialect => null;

    protected virtual IRelationalStoreFeatures? StoreFeatures => null;

    protected virtual Task<bool> HasLexicalIndexCore(
        RelationalSession session,
        RelationalEntityPlan<TEntity, TKey> plan,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct) => Task.FromResult(false);

    public async Task<IReadOnlyList<LexicalMatch<TKey>>> Search(
        LexicalQuery query,
        Filter? scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var fullText = RequireFullTextDialect();
        var plan = await BoundPlan(ct).ConfigureAwait(false);
        var (table, lexical) = RequireLexical(plan);
        await Ready(plan, ct).ConfigureAwait(false);
        await RequireIndex(fullText, plan, table, lexical, ct).ConfigureAwait(false);

        var (where, values) = Where(plan, scope);
        var parameters = PositionalParameters(values);
        var sql = fullText.BuildSearchSql(plan, lexical, query, where, parameters, RepositoryDialect);

        return await ExecuteLexicalAsync(
            fullText,
            session => AdoCommands.QueryEntitiesAsync(
                session.Connection,
                sql,
                parameters,
                session.Transaction,
                reader =>
                {
                    var scoreOrdinal = reader.GetOrdinal("koan_score");
                    var snippetOrdinal = fullText.HasNativeSnippet && query.Snippet is not null
                        ? reader.GetOrdinal("koan_snippet")
                        : -1;
                    var entity = plan.Hydrate(reader);
                    var score = Convert.ToDouble(reader.GetValue(scoreOrdinal), CultureInfo.InvariantCulture);
                    var snippet = snippetOrdinal < 0 || reader.IsDBNull(snippetOrdinal)
                        ? null
                        : reader.GetString(snippetOrdinal);
                    return new LexicalMatch<TKey>(entity.Id, score, snippet);
                },
                ct,
                maxRows: null,
                cancelAtBound: false,
                RepositoryDialect.ParameterPrefix,
                RepositoryDialect.StripParameterSigil,
                RepositoryDialect.NormalizeParameter),
            ct).ConfigureAwait(false);
    }

    public async Task<long> Rebuild(CancellationToken ct = default)
    {
        var fullText = RequireFullTextDialect();
        var plan = await BoundPlan(ct).ConfigureAwait(false);
        var (table, lexical) = RequireLexical(plan);
        await Ready(plan, ct).ConfigureAwait(false);
        SourcePlan.Demand(DataOperationEffect.Write, "lexical rebuild");
        await RequireIndex(fullText, plan, table, lexical, ct).ConfigureAwait(false);

        if (fullText.BuildRebuildSql(plan, lexical) is { } rebuildSql)
        {
            var countSql = fullText.BuildIndexedCountSql(plan, lexical);
            var rebuiltCount = await ExecuteLexicalAsync<long?>(
                fullText,
                async session =>
                {
                    await ExecuteNonQuery(session, rebuildSql, parameters: null, ct).ConfigureAwait(false);
                    return countSql is not null
                        ? await ExecuteScalarInt64(session, countSql, parameters: null, ct).ConfigureAwait(false)
                        : null;
                },
                ct).ConfigureAwait(false);
            if (rebuiltCount.HasValue)
                return rebuiltCount.Value;
        }

        var status = await Status(ct).ConfigureAwait(false);
        return status.Indexed;
    }

    public async Task<LexicalIndexStatus> Status(CancellationToken ct = default)
    {
        var fullText = RequireFullTextDialect();
        var plan = await BoundPlan(ct).ConfigureAwait(false);
        var (table, lexical) = RequireLexical(plan);
        await Ready(plan, ct).ConfigureAwait(false);

        return await ExecuteLexicalAsync(
            fullText,
            async session =>
            {
                var exists = (StoreFeatures?.SupportsLexicalIndex ?? true) &&
                             await HasLexicalIndexCore(session, plan, table, lexical, ct).ConfigureAwait(false);
                var rows = await ExecuteScalarInt64(
                    session,
                    $"SELECT {RepositoryDialect.CountExpression} FROM {plan.QualifiedTable}",
                    parameters: null,
                    ct).ConfigureAwait(false);
                var indexed = !exists
                    ? 0L
                    : fullText.BuildIndexedCountSql(plan, lexical) is { } countSql
                        ? await ExecuteScalarInt64(session, countSql, parameters: null, ct).ConfigureAwait(false)
                        : rows;

                return new LexicalIndexStatus(
                    ProviderName,
                    lexical.Fields,
                    lexical.Language,
                    exists,
                    rows,
                    indexed,
                    exists && indexed == rows);
            },
            ct).ConfigureAwait(false);
    }

    private async Task<TResult> ExecuteLexicalAsync<TResult>(
        IRelationalFullTextDialect fullText,
        Func<RelationalSession, Task<TResult>> action,
        CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            await using var session = await OpenSession(ct).ConfigureAwait(false);
            try
            {
                return await action(session).ConfigureAwait(false);
            }
            catch (Exception ex) when (fullText.ShouldRetry(ex, attempt))
            {
            }
        }
    }

    private IRelationalFullTextDialect RequireFullTextDialect() =>
        FullTextDialect ?? throw new NotSupportedException($"Lexical search is not supported by {ProviderName}.");

    private (RelationalTableDefinition Table, RelationalLexicalDefinition Lexical) RequireLexical(
        RelationalEntityPlan<TEntity, TKey> plan)
    {
        if (StoreFeatures is { } features)
        {
            var schema = Schema.Plan(plan.Mapping, features, SchemaPolicy);
            return (
                schema.Table,
                schema.Lexical ?? throw MissingLexicalDeclaration());
        }

        var declared = plan.Mapping.Lexical ?? throw MissingLexicalDeclaration();
        var table = new RelationalTableDefinition(
            string.IsNullOrWhiteSpace(SchemaPolicy.DefaultSchema) ? "dbo" : SchemaPolicy.DefaultSchema,
            plan.Table,
            [],
            plan.IdentityRoots);
        var lexical = new RelationalLexicalDefinition(
            declared.Name,
            declared.Bindings.Select(static binding => new RelationalIndexPart(
                binding.PhysicalPath,
                binding.PhysicalType,
                binding.Descriptor.Codec?.Id ?? $"clr:{binding.PhysicalType.AssemblyQualifiedName}")).ToArray(),
            declared.Language);
        return (table, lexical);
    }

    private async Task RequireIndex(
        IRelationalFullTextDialect fullText,
        RelationalEntityPlan<TEntity, TKey> plan,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct)
    {
        if (_lexicalHeld.ContainsKey(plan.Target)) return;
        CurrentTransactionUnit()?.OnRollback($"lexical:{plan.Target}", () => _lexicalHeld.TryRemove(plan.Target, out _));
        await using var session = await OpenSession(ct).ConfigureAwait(false);
        if (!await HasLexicalIndexCore(session, plan, table, lexical, ct).ConfigureAwait(false))
            throw new NotSupportedException(fullText.FormatMissingIndexError(
                typeof(TEntity), SourcePlan.Source, ProviderName, table, lexical));
        _lexicalHeld.TryAdd(plan.Target, 0);
    }

    private static NotSupportedException MissingLexicalDeclaration() =>
        new($"{typeof(TEntity).Name} declares no [Searchable] property. Place [Searchable] on the string properties to search.");
}
