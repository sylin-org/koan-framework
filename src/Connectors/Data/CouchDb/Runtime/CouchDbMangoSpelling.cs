using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Connector.CouchDb.Runtime;

internal sealed class CouchDbMangoSpelling<TKey>(Type entityType, string identityMemberName)
    : IFilterSpelling<JsonNode>
    where TKey : notnull
{
    public static readonly FilterSupport MangoSupport = FilterSupport.Of(
        scalar:
        [
            FilterOperator.Eq,
            FilterOperator.Ne,
            FilterOperator.Gt,
            FilterOperator.Gte,
            FilterOperator.Lt,
            FilterOperator.Lte,
            FilterOperator.In,
            FilterOperator.Nin,
            FilterOperator.StartsWith,
            FilterOperator.EndsWith,
            FilterOperator.Contains,
            FilterOperator.Exists
        ],
        collection:
        [
            FilterOperator.Has,
            FilterOperator.HasAny,
            FilterOperator.HasAll,
            FilterOperator.HasNone,
            FilterOperator.Size
        ],
        nestedPaths: true,
        ignoreCase: false) with
    {
        SupportsNegation = true,
        MaximumSetMembers = null
    };

    public FilterSupport Support => MangoSupport;

    internal static JsonNode MatchAll() => new JsonObject
    {
        [Infrastructure.Constants.Storage.Identity] = new JsonObject { ["$exists"] = true }
    };

    internal static JsonNode MatchNone() => new JsonObject
    {
        [Infrastructure.Constants.Storage.Identity] = new JsonObject { ["$eq"] = null }
    };

    public JsonNode And(IReadOnlyList<JsonNode> operands)
    {
        if (operands.Count == 0) return MatchAll();
        if (operands.Count == 1) return operands[0];
        var array = new JsonArray();
        foreach (var operand in operands)
            array.Add(operand.DeepClone());
        return new JsonObject { ["$and"] = array };
    }

    public JsonNode Or(IReadOnlyList<JsonNode> operands)
    {
        if (operands.Count == 0) return MatchNone();
        if (operands.Count == 1) return operands[0];
        var array = new JsonArray();
        foreach (var operand in operands)
            array.Add(operand.DeepClone());
        return new JsonObject { ["$or"] = array };
    }

    public JsonNode Not(JsonNode operand) => new JsonObject { ["$not"] = operand.DeepClone() };

    public JsonNode Eq(FilterField field, object? value, bool ignoreCase)
    {
        var path = ResolvePath(field);
        if (value is null)
            return MissingOrNull(path);

        return FieldOp(path, "$eq", ToJsonNode(value));
    }

    public JsonNode Ne(FilterField field, object? value, bool ignoreCase)
    {
        var path = ResolvePath(field);
        if (value is null)
            return PresentAndNonNull(path);

        return FieldOp(path, "$ne", ToJsonNode(value));
    }

    public JsonNode Gt(FilterField field, object? value) => Compare(field, "$gt", value, includeEqual: false, greater: true);
    public JsonNode Gte(FilterField field, object? value) => Compare(field, "$gte", value, includeEqual: true, greater: true);
    public JsonNode Lt(FilterField field, object? value) => Compare(field, "$lt", value, includeEqual: false, greater: false);
    public JsonNode Lte(FilterField field, object? value) => Compare(field, "$lte", value, includeEqual: true, greater: false);

    public JsonNode StartsWith(FilterField field, string value, bool ignoreCase)
    {
        var path = ResolvePath(field);
        var pattern = (ignoreCase ? "(?i)" : string.Empty) + @"\A" + Regex.Escape(value);
        return FieldOp(path, "$regex", JsonValue.Create(pattern));
    }

    public JsonNode EndsWith(FilterField field, string value, bool ignoreCase)
    {
        var path = ResolvePath(field);
        var pattern = (ignoreCase ? "(?i)" : string.Empty) + Regex.Escape(value) + @"\z";
        return FieldOp(path, "$regex", JsonValue.Create(pattern));
    }

    public JsonNode Contains(FilterField field, string value, bool ignoreCase)
    {
        var path = ResolvePath(field);
        var flags = ignoreCase ? "(?si)" : "(?s)";
        var pattern = flags + Regex.Escape(value);
        return FieldOp(path, "$regex", JsonValue.Create(pattern));
    }

    public JsonNode Exists(FilterField field, bool exists)
    {
        var path = ResolvePath(field);
        return exists ? PresentAndNonNull(path) : MissingOrNull(path);
    }

    public JsonNode In(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
    {
        if (values.Count == 0) return MatchNone();
        var path = ResolvePath(field);
        var array = new JsonArray();
        foreach (var value in values)
            array.Add(ToJsonNode(value));
        return FieldOp(path, "$in", array);
    }

    public JsonNode Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
    {
        if (values.Count == 0) return MatchAll();
        return Not(In(field, values, ignoreCase));
    }

    public JsonNode Has(FilterField field, object? value, bool ignoreCase)
    {
        var path = ResolvePath(field);
        return FieldOp(path, "$elemMatch", new JsonObject { ["$eq"] = ToJsonNode(value) });
    }

    public JsonNode HasAny(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        if (values.Count == 0) return MatchNone();
        var path = ResolvePath(field);
        var nonNull = new JsonArray();
        var hasNull = false;
        foreach (var value in values)
        {
            if (value is null)
                hasNull = true;
            else
                nonNull.Add(ToJsonNode(value));
        }

        if (!hasNull)
            return FieldOp(path, "$elemMatch", new JsonObject { ["$in"] = nonNull });

        var nullMatch = FieldOp(path, "$elemMatch", new JsonObject { ["$eq"] = null });
        if (nonNull.Count == 0)
            return nullMatch;

        return Or([FieldOp(path, "$elemMatch", new JsonObject { ["$in"] = nonNull }), nullMatch]);
    }

    public JsonNode HasAll(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        if (values.Count == 0) return MatchAll();
        var path = ResolvePath(field);
        var array = new JsonArray();
        foreach (var value in values)
            array.Add(ToJsonNode(value));
        return FieldOp(path, "$all", array);
    }

    public JsonNode HasNone(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        if (values.Count == 0) return MatchAll();
        return Not(HasAny(field, values, ignoreCase));
    }

    public JsonNode Size(FilterField field, int size)
    {
        if (size < 0) return MatchNone();
        var path = ResolvePath(field);
        var exact = FieldOp(path, "$size", JsonValue.Create(size));
        if (size > 0) return exact;

        return new JsonObject
        {
            ["$or"] = new JsonArray
            {
                exact,
                new JsonObject { [path] = new JsonObject { ["$exists"] = false } },
                new JsonObject { [path] = new JsonObject { ["$eq"] = null } }
            }
        };
    }

    public JsonNode HasContains(FilterField field, string value, bool ignoreCase)
        => throw new NotSupportedException("CouchDB Mango does not push down HasContains; FilterWalker leaves it residual.");

    private JsonNode Compare(FilterField field, string mangoOp, object? value, bool includeEqual, bool greater)
    {
        if (value is null) return MatchNone();
        var path = ResolvePath(field);

        if (value is Enum enumeration)
            return CompareEnum(path, enumeration, includeEqual, greater);

        // Guard against Erlang's null < number / string ordering by requiring a present non-null value.
        return new JsonObject
        {
            ["$and"] = new JsonArray
            {
                new JsonObject { [path] = new JsonObject { ["$exists"] = true } },
                new JsonObject { [path] = new JsonObject { ["$ne"] = null } },
                new JsonObject { [path] = new JsonObject { [mangoOp] = ToJsonNode(value) } }
            }
        };
    }

    private static JsonNode CompareEnum(string path, Enum target, bool includeEqual, bool greater)
    {
        var targetRank = Convert.ToDecimal(target, CultureInfo.InvariantCulture);
        var matching = new JsonArray();
        foreach (Enum member in Enum.GetValues(target.GetType()))
        {
            var rank = Convert.ToDecimal(member, CultureInfo.InvariantCulture);
            var matched = greater
                ? (includeEqual ? rank >= targetRank : rank > targetRank)
                : (includeEqual ? rank <= targetRank : rank < targetRank);
            if (matched)
                matching.Add(ToJsonNode(member));
        }

        return matching.Count == 0 ? MatchNone() : FieldOp(path, "$in", matching);
    }

    private string ResolvePath(FilterField field)
    {
        var segments = field.Path.Segments;
        if (segments.Count == 0)
            throw new InvalidOperationException("Filter field path cannot be empty.");

        if (field.Path.ManagedClrType is not null || segments[0].StartsWith('_'))
        {
            var managedSegments = new string[segments.Count + 1];
            managedSegments[0] = Infrastructure.Constants.Storage.KoanBag;
            for (var i = 0; i < segments.Count; i++)
                managedSegments[i + 1] = EscapeMangoSegment(segments[i]);
            return string.Join('.', managedSegments);
        }

        var resolved = FieldPathResolver.Resolve(entityType, field.Path);
        if (resolved.IsManaged && !string.IsNullOrEmpty(resolved.StorageName))
            return $"{Infrastructure.Constants.Storage.KoanBag}.{EscapeMangoSegment(resolved.StorageName)}";

        if (typeof(TKey) == typeof(string) &&
            resolved.Members.Count == 1 &&
            resolved.DynamicSegments is null &&
            string.Equals(resolved.Members[0].Name, identityMemberName, StringComparison.Ordinal))
        {
            return Infrastructure.Constants.Storage.Identity;
        }

        var parts = new string[segments.Count];
        for (var i = 0; i < segments.Count; i++)
        {
            var isDynamic = resolved.DynamicSegments is not null &&
                            i < resolved.DynamicSegments.Count &&
                            resolved.DynamicSegments[i];
            if (isDynamic)
            {
                parts[i] = EscapeMangoSegment(segments[i]);
            }
            else if (i < resolved.Members.Count)
            {
                parts[i] = EscapeMangoSegment(MemberJsonName(resolved.Members[i], segments[i]));
            }
            else
            {
                parts[i] = EscapeMangoSegment(JsonNamingPolicy.CamelCase.ConvertName(segments[i]));
            }
        }

        return string.Join('.', parts);
    }

    private static string MemberJsonName(MemberInfo member, string fallback)
    {
        if (member.GetCustomAttribute<JsonPropertyNameAttribute>() is { } attr &&
            !string.IsNullOrEmpty(attr.Name))
        {
            return attr.Name;
        }

        return JsonNamingPolicy.CamelCase.ConvertName(member.Name ?? fallback);
    }

    private static string EscapeMangoSegment(string segment)
        => segment.Contains('.', StringComparison.Ordinal)
            ? segment.Replace(".", @"\.", StringComparison.Ordinal)
            : segment;

    private static JsonNode FieldOp(string path, string op, JsonNode? value) => new JsonObject
    {
        [path] = new JsonObject { [op] = value }
    };

    private static JsonNode PresentAndNonNull(string path) => new JsonObject
    {
        ["$and"] = new JsonArray
        {
            new JsonObject { [path] = new JsonObject { ["$exists"] = true } },
            new JsonObject { [path] = new JsonObject { ["$ne"] = null } }
        }
    };

    private static JsonNode MissingOrNull(string path) => new JsonObject
    {
        ["$or"] = new JsonArray
        {
            new JsonObject { [path] = new JsonObject { ["$exists"] = false } },
            new JsonObject { [path] = new JsonObject { ["$eq"] = null } }
        }
    };

    // Plain scalars become nodes directly: the document options carry no metadata for them in a trimmed or NativeAOT host.
    private static JsonNode? ToJsonNode(object? value) => value switch
    {
        null => null,
        string text => JsonValue.Create(text),
        bool flag => JsonValue.Create(flag),
        int number => JsonValue.Create(number),
        long number => JsonValue.Create(number),
        double number => JsonValue.Create(number),
        decimal number => JsonValue.Create(number),
        Guid id => JsonValue.Create(id),
        _ => JsonSerializer.SerializeToNode(value, CouchDbDocumentSerialization.Options)
    };
}
