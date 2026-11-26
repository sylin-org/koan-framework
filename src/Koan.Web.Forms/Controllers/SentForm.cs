using System.Collections;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Data.Core.Commands;
using Koan.Web.Controllers;
using Koan.Web.Infrastructure;
using Microsoft.AspNetCore.Http;

namespace Koan.Web.Forms.Controllers;

/// <summary>
/// A page's form as a declared entity operation reads it (WEB-0088): the JSON object a sender reading JSON would have sent, each field under
/// the name it was sent as and typed as the member it names, so a form and JSON are admitted, written and refused by one path. The fields a
/// form carries for the framework (<see cref="KoanWebConstants.Form"/>) are not among them.
/// </summary>
internal static class SentForm
{
    public static (JsonObject Words, Reason? Unfit) Words(IFormCollection form, EntityOperation operation, JsonSerializerOptions options)
    {
        var words = new JsonObject();
        foreach (var (name, values) in form)
        {
            if (string.Equals(name, KoanWebConstants.Form.Method, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, KoanWebConstants.Form.Return, StringComparison.OrdinalIgnoreCase)) continue;
            var type = operation.Member(name)?.PropertyType;
            if (type is not null && type != typeof(string) && typeof(IEnumerable).IsAssignableFrom(type))
            {
                var array = new JsonArray();
                foreach (var value in values)
                    array.Add(JsonValue.Create(value));
                words[name] = array;
                continue;
            }

            var text = values.Count > 0 ? values[^1] : null;
            if (type is null || type == typeof(string) || type == typeof(object))
            {
                words[name] = JsonValue.Create(text);
                continue;
            }

            if (string.IsNullOrEmpty(text))
            {
                words[name] = null;
                continue;
            }

            try
            {
                words[name] = ScalarValueCoercer.Coerce(text, type, options);
            }
            catch (Exception error) when (error is JsonException or FormatException or InvalidCastException or ArgumentException or OverflowException or NotSupportedException)
            {
                return (words, EntityOperation.CannotTake(name));
            }
        }
        return (words, null);
    }

    /// <summary>What <paramref name="form"/> sent, each field with its values, excluding the <c>_method</c> override field.</summary>
    public static IReadOnlyDictionary<string, string[]> Fields(IFormCollection form)
        => form.Where(field => !string.Equals(field.Key, KoanWebConstants.Form.Method, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(field => field.Key, field => field.Value.Select(value => value ?? "").ToArray(), StringComparer.Ordinal);
}
