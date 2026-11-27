using System.Collections.Concurrent;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using Koan.Core.Json;

namespace Koan.AI;

public interface IValidatedAiOutput
{
    void Validate(ICollection<ValidationResult> results);
}

public sealed record AiShapeDescriptor(
    Type TargetType,
    JsonElement Schema,
    string SchemaName,
    string? DefaultPrompt);

public static class AiShape
{
    private static readonly ConcurrentDictionary<Type, AiShapeDescriptor> Cache = new();

    private static readonly JsonSchemaExporterOptions ExporterOptions = new()
    {
        TreatNullObliviousAsNonNullable = true,
        TransformSchemaNode = TransformSchemaNode
    };

    public static AiShapeDescriptor For<T>() => For(typeof(T));

    public static AiShapeDescriptor For(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Cache.GetOrAdd(type, BuildDescriptor);
    }

    public static bool TryParse<T>(string rawText, out T? value, out IReadOnlyList<string> errors)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            value = default;
            errors = ["AI response text is empty."];
            return false;
        }

        var cleaned = StripCodeFences(rawText);

        T? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<T>(cleaned, KoanJson.WireOptions);
        }
        catch (JsonException ex)
        {
            value = default;
            errors = [$"Invalid JSON for {typeof(T).Name}: {ex.Message}"];
            return false;
        }

        if (parsed is null)
        {
            value = default;
            errors = [$"Deserialized {typeof(T).Name} was null."];
            return false;
        }

        var validationResults = new List<ValidationResult>();
        Validator.TryValidateObject(parsed, new ValidationContext(parsed), validationResults, validateAllProperties: true);

        if (parsed is IValidatedAiOutput validated)
        {
            validated.Validate(validationResults);
        }

        if (validationResults.Count > 0)
        {
            value = default;
            errors = validationResults
                .Select(static r => string.IsNullOrWhiteSpace(r.ErrorMessage) ? "Validation failed." : r.ErrorMessage!)
                .ToArray();
            return false;
        }

        value = parsed;
        errors = [];
        return true;
    }

    public static bool TryParse(Type type, string rawText, out object? value, out IReadOnlyList<string> errors)
    {
        ArgumentNullException.ThrowIfNull(type);

        if (string.IsNullOrWhiteSpace(rawText))
        {
            value = null;
            errors = ["AI response text is empty."];
            return false;
        }

        var cleaned = StripCodeFences(rawText);

        object? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize(cleaned, type, KoanJson.WireOptions);
        }
        catch (JsonException ex)
        {
            value = null;
            errors = [$"Invalid JSON for {type.Name}: {ex.Message}"];
            return false;
        }

        if (parsed is null)
        {
            value = null;
            errors = [$"Deserialized {type.Name} was null."];
            return false;
        }

        var validationResults = new List<ValidationResult>();
        Validator.TryValidateObject(parsed, new ValidationContext(parsed), validationResults, validateAllProperties: true);

        if (parsed is IValidatedAiOutput validated)
        {
            validated.Validate(validationResults);
        }

        if (validationResults.Count > 0)
        {
            value = null;
            errors = validationResults
                .Select(static r => string.IsNullOrWhiteSpace(r.ErrorMessage) ? "Validation failed." : r.ErrorMessage!)
                .ToArray();
            return false;
        }

        value = parsed;
        errors = [];
        return true;
    }

    internal static string StripCodeFences(string rawText)
    {
        var text = rawText.Trim();
        if (!text.StartsWith("```", StringComparison.Ordinal))
        {
            return text;
        }

        var firstNewLine = text.IndexOf('\n');
        if (firstNewLine < 0)
        {
            return text;
        }

        var inner = text[(firstNewLine + 1)..];
        var lastFence = inner.LastIndexOf("```", StringComparison.Ordinal);
        if (lastFence >= 0)
        {
            inner = inner[..lastFence];
        }

        return inner.Trim();
    }

    private static AiShapeDescriptor BuildDescriptor(Type type)
    {
        var node = JsonSchemaExporter.GetJsonSchemaAsNode(KoanJson.WireOptions, type, ExporterOptions);
        using var doc = JsonDocument.Parse(node.ToJsonString());
        var schema = doc.RootElement.Clone();
        var schemaName = SanitizeSchemaName(type.Name);
        var defaultPrompt = type.GetCustomAttribute<PromptAttribute>(inherit: true)?.Template;

        return new AiShapeDescriptor(type, schema, schemaName, defaultPrompt);
    }

    private static JsonNode TransformSchemaNode(JsonSchemaExporterContext context, JsonNode schema)
    {
        if (schema is not JsonObject obj)
        {
            return schema;
        }

        var provider = (ICustomAttributeProvider?)context.PropertyInfo?.AttributeProvider ?? context.TypeInfo.Type;
        var descriptionParts = new List<string>();

        if (obj.TryGetPropertyValue("description", out var existingDescription) &&
            existingDescription is JsonValue existingVal &&
            existingVal.TryGetValue<string>(out var existingText) &&
            !string.IsNullOrWhiteSpace(existingText))
        {
            descriptionParts.Add(existingText.Trim());
        }

        foreach (var attr in provider.GetCustomAttributes(inherit: true))
        {
            switch (attr)
            {
                case DescriptionAttribute desc when !string.IsNullOrWhiteSpace(desc.Description):
                    if (!descriptionParts.Contains(desc.Description.Trim(), StringComparer.Ordinal))
                    {
                        descriptionParts.Add(desc.Description.Trim());
                    }
                    break;

                case RangeAttribute range:
                    descriptionParts.Add($"Range: [{range.Minimum}, {range.Maximum}].");
                    break;

                case MinLengthAttribute minLength:
                    descriptionParts.Add($"MinLength: {minLength.Length}.");
                    break;

                case MaxLengthAttribute maxLength:
                    descriptionParts.Add($"MaxLength: {maxLength.Length}.");
                    break;

                case RequiredAttribute:
                    descriptionParts.Add("Required.");
                    break;
            }
        }

        if (descriptionParts.Count > 0)
        {
            obj["description"] = string.Join(" ", descriptionParts);
        }

        if (obj.TryGetPropertyValue("properties", out var propsNode) && propsNode is JsonObject propsObj)
        {
            obj["additionalProperties"] = false;

            var requiredKeys = new HashSet<string>(StringComparer.Ordinal);
            var requiredArray = new JsonArray();

            if (obj.TryGetPropertyValue("required", out var existingReq) && existingReq is JsonArray existingReqArray)
            {
                foreach (var item in existingReqArray)
                {
                    if (item is JsonValue reqVal && reqVal.TryGetValue<string>(out var key) && requiredKeys.Add(key))
                    {
                        requiredArray.Add(key);
                    }
                }
            }

            foreach (var prop in propsObj)
            {
                if (requiredKeys.Add(prop.Key))
                {
                    requiredArray.Add(prop.Key);
                }
            }

            obj["required"] = requiredArray;
        }

        return obj;
    }

    private static string SanitizeSchemaName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "koan_output";
        }

        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            sb.Append(char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-' ? ch : '_');
        }

        var sanitized = sb.ToString().Trim('_');
        if (string.IsNullOrWhiteSpace(sanitized))
        {
            return "koan_output";
        }

        return sanitized.Length > 64 ? sanitized[..64] : sanitized;
    }
}

public static class AiShape<T>
{
    public static AiShapeDescriptor Descriptor { get; } = AiShape.For<T>();

    public static JsonElement Schema => Descriptor.Schema;

    public static string SchemaName => Descriptor.SchemaName;

    public static string? DefaultPrompt => Descriptor.DefaultPrompt;

    public static bool TryParse(string rawText, out T? value, out IReadOnlyList<string> errors)
        => AiShape.TryParse(rawText, out value, out errors);
}
