using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Data.Abstractions;

namespace Koan.Data.Connector.Couchbase.Runtime;

internal sealed class CouchbaseNeutralReader : INeutralRecordReader
{
    private readonly IReadOnlyList<DataRecord> _records;
    private int _next;

    private CouchbaseNeutralReader(IReadOnlyList<JsonObject> documents, NeutralRecordReaderCompletion completion)
    {
        Completion = completion;
        Fields = Shape(documents);
        _records = documents.Select(Record).ToArray();
    }

    public IReadOnlyList<DataField> Fields { get; }
    public NeutralRecordReaderCompletion Completion { get; }
    public bool HasAdditionalResultChannels => false;

    internal static CouchbaseNeutralReader Bounded(IReadOnlyList<JsonObject> documents, int take)
    {
        if (take <= 0) throw new ArgumentOutOfRangeException(nameof(take));
        var more = documents.Count > take;
        var visible = more ? documents.Take(take).ToArray() : documents;
        return new CouchbaseNeutralReader(
            visible,
            more ? NeutralRecordReaderCompletion.ProviderLimit : NeutralRecordReaderCompletion.Complete);
    }

    public ValueTask<DataRecord?> Read(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_next < _records.Count ? _records[_next++] : null);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    internal static object? Neutral(JsonNode? value) => value switch
    {
        null => null,
        JsonObject obj => new DataObject(obj.Select(property => new DataProperty(property.Key, Neutral(property.Value)))),
        JsonArray arr => new DataArray(arr.Select(Neutral)),
        JsonValue scalar => Scalar(scalar),
        _ => throw new InvalidDataException($"Couchbase returned unsupported JSON node '{value.GetType().Name}'.")
    };

    internal static object? Neutral(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => element.TryGetInt64(out var integer) ? (object)integer : element.GetDouble(),
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Array => new DataArray(element.EnumerateArray().Select(Neutral)),
        JsonValueKind.Object => new DataObject(element.EnumerateObject()
            .Select(property => new DataProperty(property.Name, Neutral(property.Value)))),
        _ => element.GetRawText()
    };

    private static object? Scalar(JsonValue value)
    {
        if (value.TryGetValue<JsonElement>(out var element))
            return Neutral(element);

        return value.GetValueKind() switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => value.TryGetValue<long>(out var integer) ? (object)integer : value.GetValue<double>(),
            JsonValueKind.String => value.GetValue<string>(),
            _ => value.ToJsonString()
        };
    }

    private static IReadOnlyList<DataField> Shape(IReadOnlyList<JsonObject> documents)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in documents)
            foreach (var property in document)
                if (seen.Add(property.Key)) names.Add(property.Key);

        return names.Select((name, ordinal) =>
        {
            var values = documents
                .Select(document => document[name])
                .Where(static value => value is not null && value.GetValueKind() != JsonValueKind.Null)
                .ToArray();
            var types = values.Select(static value => value!.GetValueKind().ToString()).Distinct().ToArray();
            var clr = values.Select(static value => Neutral(value!)?.GetType())
                .Where(static type => type is not null)
                .Distinct()
                .ToArray();
            return new DataField(
                ordinal,
                name,
                clr.Length == 1 ? clr[0] : null,
                types.Length == 1 ? types[0] : null,
                documents.Any(document => !document.TryGetPropertyValue(name, out var value) || value is null || value.GetValueKind() == JsonValueKind.Null));
        }).ToArray();
    }

    private DataRecord Record(JsonObject document)
    {
        var values = new object?[Fields.Count];
        var presence = new bool[Fields.Count];
        for (var ordinal = 0; ordinal < Fields.Count; ordinal++)
        {
            if (!document.TryGetPropertyValue(Fields[ordinal].Name, out var token)) continue;
            presence[ordinal] = true;
            values[ordinal] = Neutral(token);
        }
        return new DataRecord(Fields, values, presence);
    }
}
