using System.Linq.Expressions;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Analytics;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core;
using Koan.Data.Relational.Linq;
using Koan.Data.Relational.Mapping;

namespace Koan.Data.Relational.Execution;

public abstract partial class RelationalRepositoryBase<TEntity, TKey>
{
    public bool TryCompose(
        AnalyticsQuestion question,
        IReadOnlyDictionary<string, object?>? parameterValues,
        out AnalyticsSql sql,
        out string? corrective)
        => TryCompose(question, parameterValues, scope: null, out sql, out corrective);

    public bool TryCompose(
        AnalyticsQuestion question,
        IReadOnlyDictionary<string, object?>? parameterValues,
        Filter? scope,
        out AnalyticsSql sql,
        out string? corrective)
    {
        ArgumentNullException.ThrowIfNull(question);
        sql = null!;
        corrective = null;
        // F5 (DATA-0183): deterministic and independent of binding, so the synchronous Plan() below is never reached
        // for a Columns repository.
        if (EffectiveLayout == StorageLayout.Columns)
        {
            corrective =
                $"{SchemaInvestigationCodes.AnalyticsUnsupported}: analytics composition " +
                $"over '{typeof(TEntity).Name}' is not available on the Columns layout in this release. Use " +
                "Query/Count/Sum/Avg/Min/Max, or route the entity to a Document source.";
            return false;
        }
        var plan = Plan();

        var dialect = plan.Dialect;
        var parameters = new Dictionary<string, object?>(StringComparer.Ordinal);
        string? where = null;
        Filter? filter = null;
        if (question.WhereExpression is not null)
        {
            var typedWhere = (Expression<Func<TEntity, bool>>)question.WhereExpression;
            var bound = AnalyticsParameterBinder.Bind(
                typedWhere, question.Parameters, parameterValues, out var bindCorrective);
            if (bindCorrective is not null)
            {
                corrective = bindCorrective;
                return false;
            }
            filter = LinqFilterCompiler.Compile(bound);
        }

        if (scope is not null) filter = filter is null ? scope : Filter.All(filter, scope);
        if (filter is not null)
        {
            var translated = plan.Filter().Translate(filter);
            where = RepositoryDialect.FormatWhereClause(translated.whereSql);
            for (var index = 0; index < translated.parameters.Count; index++)
                parameters[dialect.Parameter(index).TrimStart('@', '$')] = translated.parameters[index];
        }

        if (!TryComposeMeasure(plan, question, out var measureExpr, out var measureAlias, out corrective))
            return false;

        var from = $" FROM {FromTable(plan)}" + (where is null ? string.Empty : $" WHERE {where}");
        string text;
        var outputs = new List<string>(2);
        if (question.GroupMember is { } group)
        {
            if (!TryComposeMember(plan, group, out var groupExpr, out corrective)) return false;
            text = $"SELECT {groupExpr} AS {dialect.QuoteIdent(group)}, {measureExpr} AS {dialect.QuoteIdent(measureAlias)}" +
                   from + $" GROUP BY {groupExpr} ORDER BY {dialect.QuoteIdent(group)}";
            outputs.Add(group);
            outputs.Add(measureAlias);
        }
        else
        {
            text = $"SELECT {measureExpr} AS {dialect.QuoteIdent(measureAlias)}" + from;
            outputs.Add(measureAlias);
        }

        sql = new AnalyticsSql(text, parameters, outputs, ProviderName);
        return true;
    }

    private bool TryComposeMeasure(
        RelationalEntityPlan<TEntity, TKey> plan,
        AnalyticsQuestion question,
        out string measureExpr,
        out string measureAlias,
        out string? corrective)
    {
        if (question.MeasureKind == AnalyticsMeasureKind.Count)
        {
            measureExpr = RepositoryDialect.CountExpression;
            measureAlias = "count";
            corrective = null;
            return true;
        }
        if (question.MeasureMember is null)
        {
            measureExpr = null!;
            measureAlias = null!;
            corrective = $"Measure '{question.MeasureKind}' needs a member to aggregate.";
            return false;
        }
        if (!TryComposeMember(plan, question.MeasureMember, out var read, out corrective))
        {
            measureExpr = null!;
            measureAlias = null!;
            return false;
        }
        if (question.MeasureKind is AnalyticsMeasureKind.Sum or AnalyticsMeasureKind.Average &&
            !IsNumericMember(plan, question.MeasureMember))
        {
            measureExpr = null!;
            measureAlias = null!;
            corrective = $"Sum/Average needs a numeric member; '{question.MeasureMember}' is not one.";
            return false;
        }

        var verb = question.MeasureKind switch
        {
            AnalyticsMeasureKind.Sum => "SUM",
            AnalyticsMeasureKind.Min => "MIN",
            AnalyticsMeasureKind.Max => "MAX",
            AnalyticsMeasureKind.Average => "AVG",
            _ => "COUNT"
        };
        measureExpr = $"{verb}({read})";
        measureAlias = $"{question.MeasureKind.ToString().ToLowerInvariant()}_{question.MeasureMember}";
        corrective = null;
        return true;
    }

    private static bool TryComposeMember(
        RelationalEntityPlan<TEntity, TKey> plan,
        string member,
        out string expression,
        out string? corrective)
    {
        try
        {
            var binding = plan.Mapping.Use(MappingPath.Of([member]), MappingConsumer.Projection).Bindings.Single();
            expression = RelationalMappingReads.ReadWithAliases(plan.Dialect, typeof(TEntity), binding);
            corrective = null;
            return true;
        }
        catch (Exception error) when (error is MappingValueException or InvalidOperationException)
        {
            expression = null!;
            corrective = $"Analytics cannot read member '{member}' on '{typeof(TEntity).Name}': {error.Message}";
            return false;
        }
    }

    private static bool IsNumericMember(RelationalEntityPlan<TEntity, TKey> plan, string member)
    {
        try
        {
            var binding = plan.Mapping.Use(MappingPath.Of([member]), MappingConsumer.Projection).Bindings.Single();
            var type = Nullable.GetUnderlyingType(binding.PhysicalType) ?? binding.PhysicalType;
            return type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort) ||
                   type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong) ||
                   type == typeof(float) || type == typeof(double) || type == typeof(decimal);
        }
        catch
        {
            return false;
        }
    }
}
