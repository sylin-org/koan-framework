using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Koan.AI;

internal static partial class AiTemplateRenderer
{
    [GeneratedRegex(@"\{([a-zA-Z_][a-zA-Z0-9_]*)\}")]
    private static partial Regex PlaceholderRegex();

    internal static bool HasPlaceholders(string? template)
        => !string.IsNullOrWhiteSpace(template) && PlaceholderRegex().IsMatch(template);

    internal static string? Render(string? template, object? model)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            return model is null ? null : FormatInput(model);
        }

        if (model is null)
        {
            return template;
        }

        if (model is string str)
        {
            if (!HasPlaceholders(template))
            {
                return $"{template}\n\n{str}";
            }

            return PlaceholderRegex().Replace(template, match =>
            {
                var key = match.Groups[1].Value;
                return key.Equals("input", StringComparison.OrdinalIgnoreCase) ||
                       key.Equals("text", StringComparison.OrdinalIgnoreCase) ||
                       key.Equals("value", StringComparison.OrdinalIgnoreCase) ||
                       key.Equals("candidate", StringComparison.OrdinalIgnoreCase)
                    ? str
                    : match.Value;
            });
        }

        var values = ToDictionary(model);
        if (!HasPlaceholders(template))
        {
            return $"{template}\n\n{FormatInput(model)}";
        }

        return PlaceholderRegex().Replace(template, match =>
        {
            var key = match.Groups[1].Value;
            return values.TryGetValue(key, out var val) ? val : match.Value;
        });
    }

    internal static string FormatInput(object? input)
    {
        if (input is null)
        {
            return "";
        }

        if (input is string str)
        {
            return str;
        }

        if (input.GetType().IsPrimitive || input is decimal || input is DateTime || input is DateTimeOffset || input is Guid)
        {
            return input.ToString() ?? "";
        }

        return JsonSerializer.Serialize(input, input.GetType(), AiPromptEgress.Options);
    }

    private static Dictionary<string, string> ToDictionary(object model)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (model is IDictionary<string, string> strDict)
        {
            foreach (var (k, v) in strDict)
            {
                values[k] = v;
            }
            return values;
        }

        if (model is IDictionary<string, object?> objDict)
        {
            foreach (var (k, v) in objDict)
            {
                values[k] = v?.ToString() ?? "";
            }
            return values;
        }

        var modelType = model.GetType();
        foreach (var prop in modelType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.CanRead && prop.GetIndexParameters().Length == 0 && AiPromptEgress.MayLeave(prop, modelType))
            {
                values[prop.Name] = prop.GetValue(model)?.ToString() ?? "";
            }
        }

        return values;
    }
}
