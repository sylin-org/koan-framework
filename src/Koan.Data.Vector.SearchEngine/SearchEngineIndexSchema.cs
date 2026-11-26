using System.Text.Json;
using Koan.Data.Vector.Abstractions;

namespace Koan.Data.Vector.SearchEngine;

/// <summary>Shared JSON schema and query writing/validation helpers for search-engine vector dialects.</summary>
public static class SearchEngineIndexSchema
{
    public static void WriteType(Utf8JsonWriter writer, string name, string type)
    {
        writer.WritePropertyName(name);
        writer.WriteStartObject();
        writer.WriteString("type", type);
        writer.WriteEndObject();
    }

    public static void WriteNestedProjection(Utf8JsonWriter writer, string name)
    {
        writer.WritePropertyName(name);
        writer.WriteStartObject();
        writer.WriteString("type", "nested");
        writer.WritePropertyName("properties");
        writer.WriteStartObject();
        WriteType(writer, SearchEngineConstants.Wire.Path, "keyword");
        WriteType(writer, SearchEngineConstants.Wire.Value, "keyword");
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    public static void WriteMeta(
        Utf8JsonWriter writer,
        VectorSpacePlan plan,
        string metricToken,
        Action<Utf8JsonWriter>? writeExtra = null)
    {
        writer.WritePropertyName("_meta");
        writer.WriteStartObject();
        writer.WriteString(SearchEngineConstants.Wire.Contract, SearchEngineConstants.Wire.ContractVersion);
        writer.WriteString(SearchEngineConstants.Wire.Space, plan.Name);
        writer.WriteString(SearchEngineConstants.Wire.Metric, metricToken);
        writeExtra?.Invoke(writer);
        if (plan.Model is null) writer.WriteNull(SearchEngineConstants.Wire.Model);
        else writer.WriteString(SearchEngineConstants.Wire.Model, plan.Model);
        writer.WriteEndObject();
    }

    public static void WriteCommonProperties(
        Utf8JsonWriter writer,
        Action<Utf8JsonWriter> writeVectorField)
    {
        writer.WritePropertyName("properties");
        writer.WriteStartObject();
        WriteType(writer, SearchEngineConstants.Wire.Id, "keyword");
        WriteType(writer, SearchEngineConstants.Wire.Scope, "keyword");
        writer.WritePropertyName(SearchEngineConstants.Wire.Vector);
        writer.WriteStartObject();
        writeVectorField(writer);
        writer.WriteEndObject();
        writer.WritePropertyName(SearchEngineConstants.Wire.Metadata);
        writer.WriteStartObject();
        writer.WriteString("type", "object");
        writer.WriteBoolean("enabled", false);
        writer.WriteEndObject();
        writer.WritePropertyName(SearchEngineConstants.Wire.Index);
        writer.WriteStartObject();
        writer.WriteString("type", "object");
        writer.WriteBoolean("dynamic", false);
        writer.WritePropertyName("properties");
        writer.WriteStartObject();
        WriteNestedProjection(writer, SearchEngineConstants.Wire.Values);
        WriteType(writer, SearchEngineConstants.Wire.Exists, "keyword");
        WriteNestedProjection(writer, SearchEngineConstants.Wire.Sizes);
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    public static void WriteAlias(Utf8JsonWriter writer, string alias)
    {
        writer.WritePropertyName("aliases");
        writer.WriteStartObject();
        writer.WritePropertyName(alias);
        writer.WriteStartObject();
        writer.WriteBoolean("is_write_index", true);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    public static void WriteKnnSourceFields(Utf8JsonWriter writer)
    {
        writer.WritePropertyName("_source");
        writer.WriteStartArray();
        writer.WriteStringValue(SearchEngineConstants.Wire.Id);
        writer.WriteStringValue(SearchEngineConstants.Wire.Metadata);
        writer.WriteEndArray();
    }

    public static void WriteFloatArray(Utf8JsonWriter writer, ReadOnlySpan<float> values)
    {
        writer.WriteStartArray();
        foreach (var value in values) writer.WriteNumberValue(value);
        writer.WriteEndArray();
    }

    public static bool HasText(JsonElement element, string name, string expected) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String &&
        string.Equals(value.GetString(), expected, StringComparison.Ordinal);
}
