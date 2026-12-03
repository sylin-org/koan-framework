using System.Globalization;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Connector.Mongo.Runtime;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Koan.Data.Connector.Mongo;

internal sealed partial class MongoRepository<TEntity, TKey>
{
    public async Task<object?> Aggregate(
        QueryDefinition query,
        ScalarAggregateKind kind,
        FieldPath field,
        Type resultType,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(resultType);

        var op = kind switch
        {
            ScalarAggregateKind.Sum => "$sum",
            ScalarAggregateKind.Average => "$avg",
            ScalarAggregateKind.Min => "$min",
            ScalarAggregateKind.Max => "$max",
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported scalar aggregate kind.")
        };

        var plan = _queries.Compile(query.WithoutPagination().WithCountStrategy(null));
        var resolved = FieldPathResolver.Resolve(typeof(TEntity), field);
        var logicalPath = resolved.CanonicalPath ?? field;
        var bsonField = _entity.Field(logicalPath, resolved, MappingConsumer.Projection);

        var fieldPrefix = plan.Prefix is not null ? MongoQueryCompiler<TEntity, TKey>.Envelope + "." : string.Empty;
        var fieldExpr = BuildAggregateFieldExpression(fieldPrefix, bsonField, logicalPath);

        var stages = plan.Prefix?.ToList() ?? [];
        if (plan.Prefix is null && plan.FilterDocument.ElementCount > 0)
            stages.Add(new BsonDocument("$match", plan.FilterDocument));

        stages.Add(new BsonDocument("$group", new BsonDocument
        {
            ["_id"] = BsonNull.Value,
            ["result"] = new BsonDocument(op, fieldExpr)
        }));

        var collection = await Collection(ct).ConfigureAwait(false);
        var doc = await collection
            .Aggregate<BsonDocument>(PipelineDefinition<BsonDocument, BsonDocument>.Create(stages), cancellationToken: ct)
            .SingleOrDefaultAsync(ct)
            .ConfigureAwait(false);

        if (doc is null || !doc.TryGetValue("result", out var raw) || raw.IsBsonNull)
            return null;

        var neutral = MongoValues.ToNeutral(raw);
        return neutral is null ? null : ConvertAggregateScalar(neutral, resultType);
    }

    private BsonValue BuildAggregateFieldExpression(string prefix, string canonicalField, FieldPath logicalPath)
    {
        BsonValue current = new BsonString("$" + prefix + canonicalField);
        if (_entity.IsMapped ||
            logicalPath.Segments.Count == 0 ||
            !EntityDescriptor.TryFor(typeof(TEntity), out var shape) ||
            !shape.HasRenamedMembers)
            return current;

        var priorNames = shape.GetPriorNames(logicalPath.Segments[0]);
        if (priorNames.Count == 0)
            return current;

        var suffix = logicalPath.Segments.Skip(1).ToArray();
        for (var i = 0; i < priorNames.Count; i++)
        {
            var priorField = string.Join('.', suffix.Prepend(priorNames[i]).Select(MongoEntityPlan<TEntity, TKey>.StoredName));
            current = new BsonDocument("$ifNull", new BsonArray
            {
                current,
                new BsonString("$" + prefix + priorField)
            });
        }
        return current;
    }

    private static object? ConvertAggregateScalar(object value, Type targetType)
    {
        var effective = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (effective.IsInstanceOfType(value))
            return value;

        if (effective.IsEnum)
        {
            return value is string text
                ? EnumStorageEncoding.Parse(text, effective)
                : Enum.ToObject(effective, Convert.ChangeType(value, Enum.GetUnderlyingType(effective), CultureInfo.InvariantCulture)!);
        }

        if (effective == typeof(Guid) && value is string guid)
            return Guid.Parse(guid);

        if (effective == typeof(DateOnly) && value is string date)
            return DateOnly.Parse(date, CultureInfo.InvariantCulture);

        if (effective == typeof(TimeOnly) && value is string time)
            return TimeOnly.Parse(time, CultureInfo.InvariantCulture);

        if (effective == typeof(DateTimeOffset))
        {
            if (value is DateTime dt)
                return new DateTimeOffset(dt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : dt);
            if (value is string offset)
                return DateTimeOffset.Parse(offset, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        }

        if (effective == typeof(TimeSpan))
        {
            if (value is string span)
                return TimeSpan.Parse(span, CultureInfo.InvariantCulture);
            if (value is IConvertible ticks)
                return TimeSpan.FromTicks(ticks.ToInt64(CultureInfo.InvariantCulture));
        }

        if (effective == typeof(bool))
        {
            return value switch
            {
                string s when bool.TryParse(s, out var b) => b,
                string s when long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) => n != 0,
                IConvertible c => c.ToInt64(CultureInfo.InvariantCulture) != 0,
                _ => Convert.ToBoolean(value, CultureInfo.InvariantCulture)
            };
        }

        return Convert.ChangeType(value, effective, CultureInfo.InvariantCulture);
    }
}
