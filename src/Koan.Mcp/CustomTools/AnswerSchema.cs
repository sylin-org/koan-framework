using System.Collections;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace Koan.Mcp.CustomTools;

/// <summary>
/// What a route tool answers when it succeeds, as its <c>outputSchema</c>: the type the action declares for a success — ASP.NET's own
/// <c>[ProducesResponseType]</c> with a 2xx status, or the <c>T</c> it returns as <c>ActionResult&lt;T&gt;</c> or plainly — described
/// as the application's JSON writes it, through its own contract resolver, so a member the JSON leaves out is left out and each
/// member carries its wire name. Only an object is a schema: the specification's clients refuse any other, so an action that
/// answers a list or declares nothing has none. The schema says what a member holds and never that one must be there, so an
/// answer that leaves one out, as the JSON leaves out a null, still conforms; a type met twice is described once, under
/// <c>$defs</c>.
/// </summary>
internal static class AnswerSchema
{
    public static JObject? Of(ControllerActionDescriptor action, IContractResolver resolver)
    {
        var declared = action.MethodInfo.GetCustomAttributes(inherit: true).OfType<ProducesResponseTypeAttribute>()
            .Where(produced => produced.StatusCode is >= StatusCodes.Status200OK and < StatusCodes.Status300MultipleChoices && produced.Type is { } type && type != typeof(void))
            .Select(produced => produced.Type)
            .FirstOrDefault() ?? Returned(action.MethodInfo.ReturnType);
        if (declared is null) return null;

        var builder = new Builder(resolver);
        var schema = builder.Describe(declared, root: true);
        if (schema["type"]?.Value<string>() != "object") return null;
        if (builder.Definitions.Count > 0) schema["$defs"] = builder.Definitions;
        return schema;
    }

    /// <summary>The type an action returns once its task and its <c>ActionResult&lt;T&gt;</c> are taken off; none for a result that
    /// says nothing of its body.</summary>
    private static Type? Returned(Type type)
    {
        if (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(Task<>) || type.GetGenericTypeDefinition() == typeof(ValueTask<>)))
            type = type.GetGenericArguments()[0];
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ActionResult<>)) return type.GetGenericArguments()[0];
        if (type == typeof(void) || type == typeof(Task) || type == typeof(ValueTask) || typeof(IActionResult).IsAssignableFrom(type)
            || typeof(IResult).IsAssignableFrom(type) || type == typeof(object))
            return null;
        return type;
    }

    private sealed class Builder(IContractResolver resolver)
    {
        public JObject Definitions { get; } = new();

        private readonly Dictionary<Type, string> _named = new();

        public JObject Describe(Type type, bool root = false)
        {
            var plain = Nullable.GetUnderlyingType(type) ?? type;
            if (plain == typeof(string) || plain == typeof(char) || plain == typeof(Guid) || plain == typeof(DateTime) || plain == typeof(DateTimeOffset)
                || plain == typeof(DateOnly) || plain == typeof(TimeOnly) || plain == typeof(TimeSpan) || plain == typeof(Uri) || plain.IsEnum)
                return new JObject { ["type"] = "string" };
            if (plain == typeof(bool)) return new JObject { ["type"] = "boolean" };
            if (plain == typeof(int) || plain == typeof(long) || plain == typeof(short) || plain == typeof(byte) || plain == typeof(uint) || plain == typeof(ulong))
                return new JObject { ["type"] = "integer" };
            if (plain == typeof(float) || plain == typeof(double) || plain == typeof(decimal)) return new JObject { ["type"] = "number" };
            if (plain == typeof(object) || plain.IsInterface && !typeof(IEnumerable).IsAssignableFrom(plain) || plain.IsAbstract && !typeof(IEnumerable).IsAssignableFrom(plain)
                || typeof(JToken).IsAssignableFrom(plain))
                return new JObject();

            switch (resolver.ResolveContract(plain))
            {
                case JsonDictionaryContract dictionary:
                    return new JObject { ["type"] = "object", ["additionalProperties"] = Describe(dictionary.DictionaryValueType ?? typeof(object)) };
                case JsonArrayContract array:
                    return new JObject { ["type"] = "array", ["items"] = Describe(array.CollectionItemType ?? typeof(object)) };
                case JsonObjectContract shape:
                    if (root) return Shape(shape);
                    if (!_named.TryGetValue(plain, out var name))
                    {
                        name = Name(plain);
                        _named[plain] = name;
                        Definitions[name] = new JObject();
                        Definitions[name] = Shape(shape);
                    }

                    return new JObject { ["$ref"] = "#/$defs/" + name };
                default:
                    return new JObject();
            }
        }

        private JObject Shape(JsonObjectContract shape)
        {
            var properties = new JObject();
            foreach (var property in shape.Properties.Where(property => !property.Ignored && property.Readable && property.PropertyName is { Length: > 0 }))
                properties[property.PropertyName!] = Describe(property.PropertyType ?? typeof(object));
            return new JObject { ["type"] = "object", ["properties"] = properties };
        }

        /// <summary>A definition's name: the type's own, its declaring types before it, and a number where two types share it.</summary>
        private string Name(Type type)
        {
            var name = type.IsGenericType ? type.Name[..type.Name.IndexOf('`')] : type.Name;
            for (var outer = type.DeclaringType; outer is not null; outer = outer.DeclaringType) name = outer.Name + "." + name;
            var taken = name;
            for (var n = 2; Definitions.ContainsKey(taken); n++) taken = name + n;
            return taken;
        }
    }
}
