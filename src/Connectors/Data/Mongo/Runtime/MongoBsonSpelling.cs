using System.Collections.Frozen;
using System.Globalization;
using System.Text.RegularExpressions;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Core;
using Koan.Data.Core.Filtering;
using Koan.Data.Core.Model;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Koan.Data.Connector.Mongo.Runtime;

internal sealed class MongoBsonSpelling<TEntity, TKey>(
    MongoBsonDocumentCodec<TEntity, TKey> codec,
    string prefix = "") : IFilterSpelling<BsonDocument>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    public static readonly FilterSupport MongoSupport = FilterSupport.Of(
        [
            FilterOperator.Eq, FilterOperator.Ne, FilterOperator.Gt, FilterOperator.Gte,
            FilterOperator.Lt, FilterOperator.Lte, FilterOperator.In, FilterOperator.Nin,
            FilterOperator.StartsWith, FilterOperator.EndsWith, FilterOperator.Contains,
            FilterOperator.Exists
        ],
        [
            FilterOperator.Has, FilterOperator.HasAny, FilterOperator.HasAll,
            FilterOperator.HasNone, FilterOperator.Size, FilterOperator.HasContains, FilterOperator.Exists
        ],
        nestedPaths: true,
        ignoreCase: false) with
    {
        SupportsNegation = true
    };

    public const string ComputedOrderField = "__koanOrder";
    public const string Envelope = "__koanRow";
    public const string CounterpartField = "__koanCounterpart";

    public FilterSupport Support => MongoSupport;

    public BsonDocument And(IReadOnlyList<BsonDocument> operands) => operands.Count switch
    {
        0 => new BsonDocument(),
        1 => operands[0],
        _ => new BsonDocument("$and", new BsonArray(operands))
    };

    public BsonDocument Or(IReadOnlyList<BsonDocument> operands) => operands.Count switch
    {
        0 => new BsonDocument("$expr", false),
        1 => operands[0],
        _ => new BsonDocument("$or", new BsonArray(operands))
    };

    public BsonDocument Not(BsonDocument operand) =>
        new("$nor", new BsonArray([operand]));

    public BsonDocument Eq(FilterField field, object? value, bool ignoreCase)
    {
        var path = ResolvePath(field, out var logical, out var resolved);
        return new BsonDocument(path, codec.FilterValue(logical, resolved, value));
    }

    public BsonDocument Ne(FilterField field, object? value, bool ignoreCase)
    {
        var path = ResolvePath(field, out var logical, out var resolved);
        if (value is null)
        {
            return new BsonDocument("$and", new BsonArray([
                new BsonDocument(path, new BsonDocument("$exists", true)),
                new BsonDocument(path, new BsonDocument("$ne", BsonNull.Value))
            ]));
        }
        return new BsonDocument(path, new BsonDocument("$ne", codec.FilterValue(logical, resolved, value)));
    }

    public BsonDocument Gt(FilterField field, object? value) => Compare(field, "$gt", value);
    public BsonDocument Gte(FilterField field, object? value) => Compare(field, "$gte", value);
    public BsonDocument Lt(FilterField field, object? value) => Compare(field, "$lt", value);
    public BsonDocument Lte(FilterField field, object? value) => Compare(field, "$lte", value);

    public BsonDocument StartsWith(FilterField field, string value, bool ignoreCase)
    {
        var path = ResolvePath(field, out _, out _);
        return new BsonDocument(path, new BsonRegularExpression("^" + Regex.Escape(value)));
    }

    public BsonDocument EndsWith(FilterField field, string value, bool ignoreCase)
    {
        var path = ResolvePath(field, out _, out _);
        return new BsonDocument(path, new BsonRegularExpression(Regex.Escape(value) + "$"));
    }

    public BsonDocument Contains(FilterField field, string value, bool ignoreCase)
    {
        var path = ResolvePath(field, out _, out _);
        return new BsonDocument(path, new BsonRegularExpression(Regex.Escape(value)));
    }

    public BsonDocument Exists(FilterField field, bool exists)
    {
        var path = ResolvePath(field, out _, out _);
        return exists
            ? new BsonDocument("$and", new BsonArray([
                new BsonDocument(path, new BsonDocument("$exists", true)),
                new BsonDocument(path, new BsonDocument("$ne", BsonNull.Value))
            ]))
            : new BsonDocument("$or", new BsonArray([
                new BsonDocument(path, new BsonDocument("$exists", false)),
                new BsonDocument(path, BsonNull.Value)
            ]));
    }

    public BsonDocument In(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
    {
        var path = ResolvePath(field, out var logical, out var resolved);
        return new BsonDocument(path, new BsonDocument("$in", new BsonArray(values.Select(v => codec.FilterValue(logical, resolved, v)))));
    }

    public BsonDocument Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
    {
        var path = ResolvePath(field, out var logical, out var resolved);
        var hasNull = values.Any(static v => v is null);
        var encoded = new BsonArray(values.Select(v => codec.FilterValue(logical, resolved, v)));
        var nin = new BsonDocument(path, new BsonDocument("$nin", encoded));
        return hasNull
            ? new BsonDocument("$and", new BsonArray([
                new BsonDocument(path, new BsonDocument("$exists", true)),
                nin
            ]))
            : nin;
    }

    public BsonDocument Has(FilterField field, object? value, bool ignoreCase)
    {
        var path = ResolvePath(field, out var logical, out var resolved);
        return new BsonDocument(path, codec.FilterValue(logical, resolved, value));
    }

    public BsonDocument HasAny(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        var path = ResolvePath(field, out var logical, out var resolved);
        return new BsonDocument(path, new BsonDocument("$in", new BsonArray(values.Select(v => codec.FilterValue(logical, resolved, v)))));
    }

    public BsonDocument HasAll(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        var path = ResolvePath(field, out var logical, out var resolved);
        return new BsonDocument(path, new BsonDocument("$all", new BsonArray(values.Select(v => codec.FilterValue(logical, resolved, v)))));
    }

    public BsonDocument HasNone(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        var path = ResolvePath(field, out var logical, out var resolved);
        return new BsonDocument(path, new BsonDocument("$nin", new BsonArray(values.Select(v => codec.FilterValue(logical, resolved, v)))));
    }

    public BsonDocument Size(FilterField field, int size)
    {
        var path = ResolvePath(field, out _, out _);
        return new BsonDocument(path, new BsonDocument("$size", size));
    }

    public BsonDocument HasContains(FilterField field, string value, bool ignoreCase)
    {
        var path = ResolvePath(field, out _, out _);
        return new BsonDocument(path, new BsonDocument("$elemMatch", new BsonDocument("$regex", Regex.Escape(value))));
    }

    private BsonDocument Compare(FilterField field, string op, object? value)
    {
        var path = ResolvePath(field, out var logical, out var resolved);
        if (codec.UsesEnumNames(logical, resolved))
        {
            if (value is null) return new BsonDocument("$expr", false);
            var rank = MongoBsonDocumentCodec<TEntity, TKey>.EnumOrderExpression("$" + path, resolved.ComparableType);
            var converted = FilterValueConverter.Convert(value, resolved.ComparableType);
            _ = EnumStorageEncoding.Format((Enum)converted!);
            return new BsonDocument("$expr", new BsonDocument("$and", new BsonArray
            {
                new BsonDocument("$ne", new BsonArray { rank, BsonNull.Value }),
                new BsonDocument(op, new BsonArray
                {
                    rank,
                    new BsonDecimal128(Convert.ToDecimal(converted, CultureInfo.InvariantCulture))
                })
            }));
        }

        return new BsonDocument(path, new BsonDocument(op, codec.FilterValue(logical, resolved, value)));
    }

    private string ResolvePath(FilterField field, out FieldPath logical, out ResolvedField resolved)
    {
        resolved = FieldPathResolver.Resolve(typeof(TEntity), field.Path);
        logical = resolved.CanonicalPath ?? field.Path;
        return prefix + codec.Field(logical, resolved, MappingConsumer.Filter);
    }

    internal BsonDocument TranslateSimpleFilter(Filter filter)
    {
        var walked = FilterWalker.Walk(filter, this, typeof(TEntity));
        if (walked.Residual is not null)
            throw new NotSupportedException($"MongoDB could not push down filter clause cleanly ({walked.Residual.GetType().Name}).");
        return walked.MatchesNone ? new BsonDocument("$expr", false) : (walked.Node ?? new BsonDocument());
    }

    /// <summary>Whether MongoDB orders by every term of <paramref name="order"/> (the window is applied whole or not at all).
    /// A term the mapping cannot order by one scalar field (a composite identity spread over several fields) is not the
    /// store's: the declaration answers no and Koan judges the window, rather than the judge throwing.</summary>
    internal bool Orders(IReadOnlyList<SortSpec> order)
    {
        if (order.Count == 0) return true;
        try
        {
            return Sort(order, enveloped: false).HandledCount == order.Count;
        }
        catch (MappingValueException)
        {
            return false;
        }
    }

    internal MongoQueryPlan Compile(
        QueryDefinition query,
        Func<CounterpartQueryTarget, string>? resolveCounterpart,
        int? hardLimit = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        var relational = Filter.HasCounterpart(query.Filter);
        if (!relational)
        {
            // The window (order, seek, take) is applied whole: the order spelled in full, the seek joined to the filter.
            var (orderCount, sortDef, computed, sortDoc) = Sort(query.Sort, enveloped: false);
            var canSort = orderCount == query.Sort.Count;
            var filter = canSort ? Koan.Data.Core.Querying.StoreWindow.FilterWithSeek(query) : query.Filter;
            var walked = filter is null ? null : FilterWalker.Walk(filter, this, typeof(TEntity));
            if (walked is { MatchesNone: true })
            {
                return new MongoQueryPlan(
                    new BsonDocument("$expr", false),
                    null,
                    0,
                    0,
                    FilterHandled: true,
                    WindowApplied: query.HasWindow && canSort,
                    query.CountStrategy is null ? CountExecutionKind.None : CountExecutionKind.Exact,
                    new BsonDocument("$expr", false),
                    null,
                    null,
                    Prefix: null,
                    Projection: BuildProjection(query.Select),
                    MatchesNone: true);
            }

            var filterHandled = walked?.Residual is null;
            var filterDoc = walked?.Node ?? new BsonDocument();
            var windowApplied = query.HasWindow && canSort && filterHandled;
            var limit = hardLimit ?? (query.HasPagination && windowApplied ? query.EffectivePageSize() : (int?)null);
            var skip = hardLimit is null && query.HasPagination && windowApplied ? query.EffectiveOffset() : 0;
            var projection = BuildProjection(query.Select);
            return new MongoQueryPlan(
                filterDoc,
                sortDef,
                skip,
                limit,
                filterHandled,
                windowApplied,
                filterHandled && query.CountStrategy is not null ? CountExecutionKind.Exact : CountExecutionKind.None,
                filterDoc,
                computed,
                sortDoc,
                Prefix: null,
                Projection: projection,
                MatchesNone: false);
        }

        var envelopedSpelling = new MongoBsonSpelling<TEntity, TKey>(codec, Envelope + ".");
        var prefixStages = new List<BsonDocument>
        {
            new("$replaceRoot", new BsonDocument("newRoot", new BsonDocument(Envelope, "$$ROOT")))
        };
        if (MandatoryRowPredicate(Koan.Data.Core.Querying.StoreWindow.FilterWithSeek(query)!) is { } mandatory)
            prefixStages.Insert(0, new BsonDocument("$match", TranslateSimpleFilter(mandatory)));

        var leaves = new Dictionary<BoundSameIdInFilter, string>();
        BsonDocument Counterpart(BoundSameIdInFilter bound)
        {
            if (Filter.HasCounterpart(bound.Predicate))
                throw new NotSupportedException("MongoDB nested counterpart predicates are unsupported.");
            if (!leaves.TryGetValue(bound, out var slot))
            {
                var collection = resolveCounterpart?.Invoke(bound.Target)
                    ?? throw new NotSupportedException("MongoDB counterpart target has not been bound by Data.");
                var inner = TranslateSimpleFilter(bound.Predicate);
                slot = CounterpartField + leaves.Count.ToString(CultureInfo.InvariantCulture);
                leaves.Add(bound, slot);
                prefixStages.Add(new BsonDocument("$lookup", new BsonDocument
                {
                    ["from"] = collection,
                    ["let"] = new BsonDocument("identity", "$" + Envelope + "._id"),
                    ["pipeline"] = new BsonArray
                    {
                        new BsonDocument("$match", new BsonDocument("$expr",
                            new BsonDocument("$eq", new BsonArray { "$_id", "$$identity" }))),
                        new BsonDocument("$match", inner),
                        new BsonDocument("$limit", 1),
                        new BsonDocument("$project", new BsonDocument("_id", 1))
                    },
                    ["as"] = slot
                }));
            }
            return new BsonDocument(slot + ".0", new BsonDocument("$exists", true));
        }

        BsonDocument VisitCounterpart(Filter f) => f switch
        {
            AllOf all => all.Operands.Count == 0
                ? new BsonDocument()
                : all.Operands.Count == 1
                    ? VisitCounterpart(all.Operands[0])
                    : new BsonDocument("$and", new BsonArray(all.Operands.Select(VisitCounterpart))),
            AnyOf any => any.Operands.Count == 0
                ? new BsonDocument("$expr", false)
                : any.Operands.Count == 1
                    ? VisitCounterpart(any.Operands[0])
                    : new BsonDocument("$or", new BsonArray(any.Operands.Select(VisitCounterpart))),
            Not not => new BsonDocument("$nor", new BsonArray([VisitCounterpart(not.Operand)])),
            FieldFilter ff => envelopedSpelling.TranslateSimpleFilter(ff),
            BoundSameIdInFilter bound => Counterpart(bound),
            SameIdInFilter => throw new NotSupportedException("MongoDB counterpart nodes require Data binding."),
            ClrFilter => throw new NotSupportedException("MongoDB counterpart queries do not support CLR residuals."),
            _ => throw new NotSupportedException($"MongoDB does not support filter node '{f.GetType().Name}'.")
        };

        var matchDoc = VisitCounterpart(Koan.Data.Core.Querying.StoreWindow.FilterWithSeek(query)!);
        prefixStages.Add(new BsonDocument("$match", matchDoc));

        var (cpOrderCount, cpSortDef, cpComputed, cpSortDoc) = Sort(query.Sort, enveloped: true);
        if (cpOrderCount != query.Sort.Count)
            throw new NotSupportedException("MongoDB counterpart queries require a fully native sort before reading candidates.");

        var cpLimit = hardLimit ?? (query.HasPagination ? query.EffectivePageSize() : (int?)null);
        var cpSkip = hardLimit is null && query.HasPagination ? query.EffectiveOffset() : 0;
        return new MongoQueryPlan(
            matchDoc,
            cpSortDef,
            cpSkip,
            cpLimit,
            FilterHandled: true,
            WindowApplied: query.HasWindow,
            query.CountStrategy is null ? CountExecutionKind.None : CountExecutionKind.Exact,
            matchDoc,
            cpComputed,
            cpSortDoc,
            Prefix: prefixStages,
            Projection: BuildProjection(query.Select),
            MatchesNone: false);
    }

    private BsonDocument? BuildProjection(IReadOnlyList<FieldPath>? select)
    {
        if (select is null || select.Count == 0)
            return null;

        var projection = new BsonDocument();
        if (!codec.IsMapped)
        {
            projection[Infrastructure.Constants.Storage.Identity] = 1;
            AddProjectedField(projection, EntityFamilyStorage.TypeField);
        }
        else
        {
            foreach (var part in codec.Mapping!.Identity.Parts)
            {
                var binding = codec.Mapping.Bindings.Single(candidate => candidate.Id == part.Id);
                AddProjectedField(projection, MongoValues.Path(binding.PhysicalPath));
            }
        }

        var shape = !codec.IsMapped && EntityDescriptor.TryFor(typeof(TEntity), out var resolvedShape)
            ? resolvedShape
            : null;

        foreach (var path in select)
        {
            if (path.Segments.Count == 0)
                return null;

            try
            {
                var resolved = FieldPathResolver.Resolve(typeof(TEntity), path);
                var logicalPath = resolved.CanonicalPath ?? path;
                var bsonField = codec.Field(logicalPath, resolved, MappingConsumer.Projection);
                AddProjectedField(projection, bsonField);

                if (shape is { HasRenamedMembers: true } && logicalPath.Segments.Count > 0)
                {
                    var priorNames = shape.GetPriorNames(logicalPath.Segments[0]);
                    if (priorNames.Count > 0)
                    {
                        var suffix = logicalPath.Segments.Skip(1).ToArray();
                        foreach (var prior in priorNames)
                        {
                            var priorBson = string.Join('.', suffix.Prepend(prior).Select(MongoBsonDocumentCodec<TEntity, TKey>.StoredName));
                            AddProjectedField(projection, priorBson);
                        }
                    }
                }
            }
            catch (MappingValueException)
            {
                return null;
            }
        }

        return projection;
    }

    private static void AddProjectedField(BsonDocument projection, string field)
    {
        if (projection.Contains(field))
            return;

        var prefixDot = field + ".";
        List<string>? toRemove = null;
        foreach (var element in projection)
        {
            if (field.StartsWith(element.Name + ".", StringComparison.Ordinal))
                return;
            if (element.Name.StartsWith(prefixDot, StringComparison.Ordinal))
                (toRemove ??= []).Add(element.Name);
        }

        if (toRemove is not null)
        {
            foreach (var child in toRemove)
                projection.Remove(child);
        }

        projection[field] = 1;
    }

    private (int HandledCount, SortDefinition<BsonDocument>? Definition, BsonDocument? Computed, BsonDocument? SortDocument) Sort(
        IReadOnlyList<SortSpec> requested,
        bool enveloped)
    {
        if (requested.Count == 0)
            return (0, null, null, enveloped ? new BsonDocument(Envelope + "._id", 1) : null);

        var parts = new List<SortDefinition<BsonDocument>>(requested.Count);
        var order = new BsonDocument();
        var added = new BsonDocument();
        var handled = 0;

        foreach (var sort in requested)
        {
            string name;
            var computedKey = false;
            if (sort.Path.TraversesCollection || sort.Aggregation != SortAggregation.None)
            {
                var expression = codec.CollectionOrderExpression(sort.Path, sort.Aggregation);
                if (expression is null) break;
                name = ComputedOrderField + handled.ToString(CultureInfo.InvariantCulture);
                computedKey = true;
                added[name] = enveloped ? EnvelopeExpression(expression) : expression;
            }
            else
            {
                var path = FieldPath.Of(sort.Path.Members.Select(static member => member.Name).ToArray());
                var resolved = FieldPathResolver.Resolve(typeof(TEntity), path);
                name = codec.Field(path, resolved, MappingConsumer.Order);
                if (codec.UsesEnumNames(path, resolved, MappingConsumer.Order))
                {
                    var expression = MongoBsonDocumentCodec<TEntity, TKey>.EnumOrderExpression("$" + name, resolved.ComparableType);
                    name = ComputedOrderField + handled.ToString(CultureInfo.InvariantCulture);
                    computedKey = true;
                    added[name] = enveloped ? EnvelopeExpression(expression) : expression;
                }
            }

            if (enveloped && !computedKey) name = Envelope + "." + name;
            parts.Add(sort.Desc
                ? Builders<BsonDocument>.Sort.Descending(name)
                : Builders<BsonDocument>.Sort.Ascending(name));
            order[name] = sort.Desc ? -1 : 1;
            handled++;
        }

        if (handled != requested.Count)
            return (0, null, null, null);

        if (enveloped && !order.Contains(Envelope + "._id")) order[Envelope + "._id"] = 1;
        if (enveloped || added.ElementCount > 0)
            return (handled, null, added.ElementCount > 0 ? added : null, order);

        return (handled, Builders<BsonDocument>.Sort.Combine(parts), null, null);
    }

    private static Filter? MandatoryRowPredicate(Filter filter)
    {
        if (!Filter.HasCounterpart(filter)) return filter;
        if (filter is not AllOf all) return null;
        Filter? result = null;
        foreach (var operand in all.Operands) result = Filter.And(result, MandatoryRowPredicate(operand));
        return result;
    }

    private static BsonValue EnvelopeExpression(BsonValue value) => value switch
    {
        BsonString text when text.Value.StartsWith("$", StringComparison.Ordinal) &&
                             !text.Value.StartsWith("$$", StringComparison.Ordinal) =>
            new BsonString("$" + Envelope + "." + text.Value[1..]),
        BsonDocument document => new BsonDocument(document.Elements.Select(element =>
            new BsonElement(element.Name, element.Name == "$literal" ? element.Value : EnvelopeExpression(element.Value)))),
        BsonArray array => new BsonArray(array.Select(EnvelopeExpression)),
        _ => value
    };
}

internal sealed record MongoQueryPlan(
    FilterDefinition<BsonDocument> Filter,
    SortDefinition<BsonDocument>? Sort,
    int Skip,
    int? Limit,
    bool FilterHandled,
    bool WindowApplied,
    CountExecutionKind CountExecution,
    BsonDocument FilterDocument,
    BsonDocument? Computed,
    BsonDocument? SortDocument,
    IReadOnlyList<BsonDocument>? Prefix = null,
    BsonDocument? Projection = null,
    bool MatchesNone = false);
