using System.Collections.Concurrent;
using System.Globalization;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Relational.Execution;

public sealed partial class RelationalStore<TEntity, TKey>
{
    private readonly ConcurrentDictionary<string, byte> _lexicalHeld = new(StringComparer.Ordinal);

    private IRelationalFullText? FullText => _bindingPlan.FullText;

    private async Task<IReadOnlyList<LexicalMatch<TKey>>> SearchCore(
        LexicalQuery query,
        Filter? scope,
        ContainerName container,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var fullText = RequireFullTextDialect();
        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        var (table, lexical) = RequireLexical(route);
        await RequireIndex(fullText, route, table, lexical, ct).ConfigureAwait(false);

        var target = LexicalTargetOf(route);
        var (where, values) = Where(route, scope);
        var parameters = PositionalParameters(values);
        var sql = fullText.BuildSearchSql(target, lexical, query, where, parameters, Dialect);

        return await ExecuteLexical(
            fullText,
            session => AdoCommands.QueryEntities(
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
                    var entity = route.Bound.Hydrate(reader);
                    var score = Convert.ToDouble(reader.GetValue(scoreOrdinal), CultureInfo.InvariantCulture);
                    var snippet = snippetOrdinal < 0 || reader.IsDBNull(snippetOrdinal)
                        ? null
                        : reader.GetString(snippetOrdinal);
                    return new LexicalMatch<TKey>(entity.Id, score, snippet);
                },
                ct,
                maxRows: null,
                cancelAtBound: false,
                Dialect.ParameterPrefix(),
                Dialect.StripParameterSigil,
                NormalizeParam),
            ct).ConfigureAwait(false);
    }

    private async Task<long> RebuildCore(ContainerName container, CancellationToken ct)
    {
        var fullText = RequireFullTextDialect();
        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        var (table, lexical) = RequireLexical(route);
        SourcePlan.Demand(DataOperationEffect.Write, "lexical rebuild");
        await RequireIndex(fullText, route, table, lexical, ct).ConfigureAwait(false);

        var target = LexicalTargetOf(route);
        if (fullText.BuildRebuildSql(target, lexical) is { } rebuildSql)
        {
            var countSql = fullText.BuildIndexedCountSql(target, lexical);
            var rebuiltCount = await ExecuteLexical<long?>(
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

        var status = await StatusCore(container, ct).ConfigureAwait(false);
        return status.Indexed;
    }

    private async Task<LexicalIndexStatus> StatusCore(ContainerName container, CancellationToken ct)
    {
        var fullText = RequireFullTextDialect();
        var route = await EnsureRoute(container, ct).ConfigureAwait(false);
        var (table, lexical) = RequireLexical(route);
        var target = LexicalTargetOf(route);

        return await ExecuteLexical(
            fullText,
            async session =>
            {
                var exists = await HasLexicalIndex(table, lexical, ct).ConfigureAwait(false);
                var rows = await ExecuteScalarInt64(
                    session,
                    route.CountAllSql,
                    parameters: null,
                    ct).ConfigureAwait(false);
                var indexed = !exists
                    ? 0L
                    : fullText.BuildIndexedCountSql(target, lexical) is { } countSql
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

    private static RelationalFullTextTarget LexicalTargetOf(RelationalRoutePlan<TEntity, TKey> route) =>
        new(route.TableName, route.QualifiedTable.Quoted, route.SelectQualified, route.Bound.IdentityRoots);

    private async Task<bool> HasLexicalIndex(
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct)
    {
        var ddl = _operations.CreateDdl();
        try
        {
            return await ddl.HasLexicalIndex(table, lexical, ct).ConfigureAwait(false);
        }
        finally
        {
            await DisposeDdl(ddl).ConfigureAwait(false);
        }
    }

    private async Task<TResult> ExecuteLexical<TResult>(
        IRelationalFullText fullText,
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

    private IRelationalFullText RequireFullTextDialect() =>
        FullText ?? throw new NotSupportedException($"Lexical search is not supported by {ProviderName}.");

    private static (RelationalTableDefinition Table, RelationalLexicalDefinition Lexical) RequireLexical(
        RelationalRoutePlan<TEntity, TKey> route) =>
        (route.SchemaPlan.Table,
         route.SchemaPlan.Lexical ?? throw MissingLexicalDeclaration());

    private async Task RequireIndex(
        IRelationalFullText fullText,
        RelationalRoutePlan<TEntity, TKey> route,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct)
    {
        if (_lexicalHeld.ContainsKey(route.Target)) return;
        _operations.CurrentTransactionUnit?.Invoke()?.OnRollback(
            $"lexical:{route.Target}",
            () => _lexicalHeld.TryRemove(route.Target, out _));
        if (!await HasLexicalIndex(table, lexical, ct).ConfigureAwait(false))
            throw new NotSupportedException(fullText.FormatMissingIndexError(
                typeof(TEntity), SourcePlan.Source, ProviderName, table, lexical));
        _lexicalHeld.TryAdd(route.Target, 0);
    }

    private static NotSupportedException MissingLexicalDeclaration() =>
        new($"{typeof(TEntity).Name} declares no [Searchable] property. Place [Searchable] on the string properties to search.");
}
