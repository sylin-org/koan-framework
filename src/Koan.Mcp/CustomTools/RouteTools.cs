using System.Collections;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Koan.Core.Json;
using Koan.Web.Attributes;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing.Patterns;

namespace Koan.Mcp.CustomTools;

/// <summary>
/// Projects <c>[Tool]</c> actions as custom tools (ARCH-0141). Name, description, input schema and the schema of what a success
/// answers, where the action declares it (<see cref="AnswerSchema"/>), all come from the action,
/// which has no other definition: its route, its parameters and the properties of its input type. Where the application reads by
/// address (AI-0042), a route with values takes its <c>address</c> in their place. A field the write cannot do without is listed as
/// required, and a closed choice as the words it takes. An operation of a declared entity controller takes
/// what it declares (WEB-0087): its route values, the members it writes, its input, a collection's <c>after</c> and <c>size</c> (DATA-0170) and, where its
/// controller serves partitions, <c>set</c>.
/// </summary>
internal static class RouteTools
{
    /// <summary>The tools of every [Tool] route; <paramref name="pagination"/> is the host's page bounds, which a declared collection's
    /// <c>size</c> states as REST clamps it, and <paramref name="jsonOptions"/> the contract the application's JSON writes its answers by,
    /// which a route's declared answer is described through.</summary>
    public static IEnumerable<McpCustomTool> Discover(IActionDescriptorCollectionProvider actions, PaginationSafetyBounds pagination, bool addressed = false,
        JsonSerializerOptions? jsonOptions = null)
    {
        var exposed = actions.ActionDescriptors.Items.OfType<ControllerActionDescriptor>()
            .Where(action => ToolAttribute.Exposes(action.MethodInfo, action.ControllerTypeInfo) || IsCommandTool(action.ControllerTypeInfo))
            .ToList();
        var options = jsonOptions ?? KoanJson.WireOptions;
        // [HttpGet] and [HttpHead] on one action make two descriptors of one read, and that is one tool.
        return exposed.Where(action => !(Answers(action, HttpMethods.Head) && exposed.Any(other => other.MethodInfo == action.MethodInfo
                && other.AttributeRouteInfo?.Template == action.AttributeRouteInfo?.Template && Answers(other, HttpMethods.Get))))
            .Select(action => Build(action, pagination, addressed, options));
    }

    private static bool IsCommandTool(Type controllerType)
        => CommandEndpointRegistry.CommandTypeOf(controllerType) is { } commandType
           && (commandType.IsDefined(typeof(ToolAttribute), inherit: false)
               || commandType.IsDefined(typeof(McpAttribute), inherit: true)
               || commandType.IsDefined(typeof(McpEntityAttribute), inherit: true)
               || commandType.IsDefined(typeof(McpToolAttribute), inherit: false));

    private static bool Answers(ControllerActionDescriptor action, string method)
        => action.ActionConstraints?.OfType<HttpMethodActionConstraint>().FirstOrDefault()?.HttpMethods.FirstOrDefault() is { } first
           && string.Equals(first, method, StringComparison.OrdinalIgnoreCase);

    private static McpCustomTool Build(ControllerActionDescriptor action, PaginationSafetyBounds pagination, bool addressed, JsonSerializerOptions jsonOptions)
    {
        var where = $"{action.ControllerTypeInfo.Name}.{action.MethodInfo.Name}";
        if (action.AttributeRouteInfo?.Template is not { } template)
            throw new InvalidOperationException($"[Tool] on {where} needs an attribute route: a tool is a request to one.");

        var pattern = RoutePatternFactory.Parse(template);
        var method = action.ActionConstraints?.OfType<HttpMethodActionConstraint>().FirstOrDefault()?.HttpMethods.FirstOrDefault() ?? HttpMethods.Post;
        var output = AnswerSchema.Of(action, jsonOptions);

        if (CommandEndpointRegistry.CommandTypeOf(action.ControllerTypeInfo) is { } commandType)
        {
            var toolAttr = commandType.GetCustomAttribute<ToolAttribute>(inherit: false);
            var mcpAttr = commandType.GetCustomAttribute<McpEntityAttribute>(inherit: true);
            var mcpToolAttr = commandType.GetCustomAttribute<McpToolAttribute>(inherit: false);
            var commandName = toolAttr?.Name
                ?? NullIfBlank(mcpAttr?.Name)
                ?? NullIfBlank(mcpToolAttr?.Name)
                ?? Derive(pattern, toolAttr?.Particle ?? method);
            if (!ToolName.IsGood(commandName))
                throw new InvalidOperationException($"The tool name '{commandName}' of {commandType.Name} is not {ToolName.Rule}. State one with [Tool(Name = ...)].");

            var (cmdSchema, cmdQuery, cmdBodyField, cmdTakesAddress) = CommandInput(commandType, pattern, template, addressed);
            var cmdDescription = NullIfBlank(commandType.GetCustomAttribute<DescriptionAttribute>(inherit: true)?.Description)
                ?? NullIfBlank(mcpAttr?.Description)
                ?? NullIfBlank(mcpToolAttr?.Description)
                ?? NullIfBlank(commandType.GetCustomAttribute<McpDescriptionAttribute>(inherit: true)?.Description);
            var cmdStated = toolAttr?.Stated ?? default;
            return McpCustomToolRegistry.Assemble(
                commandName,
                cmdDescription ?? $"{method} /{template.TrimStart('/')}",
                cmdSchema,
                action.MethodInfo,
                isMutation: true,
                gateAction: EntityAuthorization.ActionOf(method),
                readOnly: false,
                destructive: cmdStated.Destructive ?? (HttpMethods.IsDelete(method) ? true : null),
                idempotent: cmdStated.Idempotent ?? (HttpMethods.IsPut(method) || HttpMethods.IsDelete(method)),
                openWorld: cmdStated.OpenWorld,
                route: new RouteTool(action, method, pattern, cmdQuery, cmdBodyField, cmdTakesAddress),
                output: output);
        }

        var attribute = action.MethodInfo.GetCustomAttribute<ToolAttribute>(inherit: false);
        var name = attribute?.Name ?? Derive(pattern, attribute?.Particle ?? method);
        if (!ToolName.IsGood(name))
            throw new InvalidOperationException($"The tool name '{name}' of {where} is not {ToolName.Rule}. State one with [Tool(Name = ...)].");

        var (schema, query, bodyField, takesAddress) = Input(action, pattern, method, where, pagination, addressed);
        var isGet = HttpMethods.IsGet(method) || HttpMethods.IsHead(method);
        var description = action.MethodInfo.GetCustomAttribute<DescriptionAttribute>()?.Description;
        // What a route's method promises, and nothing it does not. Whether a POST only adds, or reaches beyond the application, is the action's to say: the specification reads a hint left out as "it may", and a false one here would tell every client that follows it something untrue.
        var stated = attribute?.Stated ?? default;
        var forAll = action.ControllerTypeInfo.GetCustomAttribute<ToolAttribute>(inherit: false)?.Stated ?? default;
        return McpCustomToolRegistry.Assemble(name, description ?? $"{method} /{template}", schema, action.MethodInfo, !isGet,
            readOnly: isGet,
            destructive: isGet ? false : stated.Destructive ?? forAll.Destructive ?? (HttpMethods.IsDelete(method) ? true : null),
            idempotent: isGet || (stated.Idempotent ?? forAll.Idempotent ?? (HttpMethods.IsPut(method) || HttpMethods.IsDelete(method))),
            openWorld: stated.OpenWorld ?? forAll.OpenWorld ?? (isGet ? false : null),
            gateAction: EntityAuthorization.ActionOf(method), route: new RouteTool(action, method, pattern, query, bodyField, takesAddress), output: output);
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>The route's literal segments, then the particle or HTTP method: <c>/data/posts/{id}</c> with <c>getById</c> makes
    /// <c>data_posts_get_by_id</c>.</summary>
    private static string Derive(RoutePattern pattern, string particle)
        => ToolName.Of(pattern.PathSegments.SelectMany(segment => segment.Parts).OfType<RoutePatternLiteralPart>().Select(part => part.Content).Append(particle));

    private static (JsonObject Schema, IReadOnlySet<string> Query, string? BodyField, bool TakesAddress) Input(ControllerActionDescriptor action, RoutePattern pattern, string method, string where, PaginationSafetyBounds pagination, bool addressed)
    {
        var template = action.AttributeRouteInfo!.Template!;
        var properties = new JsonObject();
        var required = new JsonArray();
        var query = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? bodyField = null;
        var routed = pattern.Parameters.ToDictionary(parameter => parameter.Name, StringComparer.OrdinalIgnoreCase);
        var isRead = HttpMethods.IsGet(method) || HttpMethods.IsHead(method);
        var bodiless = isRead || HttpMethods.IsDelete(method);
        bool AsQuery(BindingSource? source) => source == BindingSource.Query || (bodiless && source != BindingSource.Body);
        var operation = EntityOperation.IsEntityOperation(action.MethodInfo) ? EntityOperation.Of(action.MethodInfo, action.ControllerTypeInfo) : null;
        var declared = operation?.Declared == true;
        var tookBody = false;

        void Field(string name, Type type, ICustomAttributeProvider[] sources, bool isRequired, bool asQuery)
        {
            var schema = McpCustomToolRegistry.BuildParameterSchema(type);
            var described = sources.SelectMany(source => source.GetCustomAttributes(typeof(DescriptionAttribute), true)).OfType<DescriptionAttribute>().FirstOrDefault();
            if (described is not null) schema["description"] = described.Description;
            // A closed choice the action declares with [AllowedValues] is listed as the words it takes; a null among them only says it may be left out.
            if (sources.SelectMany(source => source.GetCustomAttributes(typeof(AllowedValuesAttribute), true)).OfType<AllowedValuesAttribute>().FirstOrDefault() is { } allowed)
                schema["enum"] = new JsonArray(allowed.Values.OfType<object>().Select(value => (JsonNode?)(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "")).ToArray());
            if (asQuery && IsComplex(type))
                throw new InvalidOperationException($"{where} reads '{name}', a nested object, from its query, which a tool call cannot carry. Flatten it, or take it from the body.");
            properties[name] = schema;
            if (isRequired) required.Add(name);
            if (asQuery) query.Add(name);
        }

        foreach (var parameter in action.Parameters.OfType<ControllerParameterDescriptor>())
        {
            var source = parameter.BindingInfo?.BindingSource;
            if (parameter.ParameterType == typeof(CancellationToken) || source == BindingSource.Services || source == BindingSource.Special) continue;
            if (source == BindingSource.FormFile || source == BindingSource.Header || typeof(IFormFile).IsAssignableFrom(parameter.ParameterType))
                throw new InvalidOperationException($"{where} takes '{parameter.Name}' from {(source ?? BindingSource.FormFile).DisplayName}, which a tool call cannot carry. Move it to a controller without [Tool].");

            var attributes = new ICustomAttributeProvider[] { parameter.ParameterInfo };
            var bound = parameter.BindingInfo?.BinderModelName ?? parameter.Name;
            // A declared operation takes no value its route and body do not name: a singleton's key is its controller's to know.
            if (declared && !routed.ContainsKey(bound) && source != BindingSource.Body) continue;
            if (routed.TryGetValue(bound, out var route))
                Field(route.Name, parameter.ParameterType, attributes, IsRequired(route), asQuery: false);
            else if (!IsComplex(parameter.ParameterType))
            {
                // A body that is one value, or a list: the argument of that name is the whole body.
                if (source == BindingSource.Body) bodyField = Camel(bound);
                Field(Camel(bound), parameter.ParameterType, attributes, parameter.ParameterInfo.IsDefined(typeof(RequiredAttribute), true), AsQuery(source));
            }
            else
            {
                tookBody |= source == BindingSource.Body;
                var constructor = parameter.ParameterType.GetConstructors().OrderByDescending(c => c.GetParameters().Length).FirstOrDefault();
                foreach (var property in parameter.ParameterType.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite)
                             .Where(p => source != BindingSource.Body || operation?.Writes is not { } writes || writes.Any(member => member.Name == p.Name)))
                {
                    var argument = constructor?.GetParameters().FirstOrDefault(p => string.Equals(p.Name, property.Name, StringComparison.OrdinalIgnoreCase));
                    ICustomAttributeProvider[] sources = argument is null ? [property] : [property, argument];
                    var named = sources.SelectMany(s => s.GetCustomAttributes(true)).OfType<IModelNameProvider>().FirstOrDefault(n => n.Name is { Length: > 0 })?.Name
                                ?? property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? Camel(property.Name);
                    var needed = sources.Any(s => s.IsDefined(typeof(RequiredAttribute), true))
                                 || (source == BindingSource.Body && operation?.WritesRequired.Contains(property.Name) == true);
                    Field(named, property.PropertyType, sources, needed, AsQuery(source));
                }
            }
        }

        if (declared)
        {
            // What a declared operation writes travels in its body, its input beside it or in a read's query, and its partition in the query.
            if (!tookBody && operation!.Writes is { } writes)
                foreach (var member in writes)
                    Field(EntityOperation.WireName(member), member.PropertyType, [member],
                        member.IsDefined(typeof(RequiredAttribute), true) || operation.WritesRequired.Contains(member.Name), asQuery: false);
            var constructor = operation!.Input?.GetConstructors().OrderByDescending(c => c.GetParameters().Length).FirstOrDefault();
            foreach (var member in operation.InputMembers)
            {
                var argument = constructor?.GetParameters().FirstOrDefault(p => string.Equals(p.Name, member.Name, StringComparison.OrdinalIgnoreCase));
                ICustomAttributeProvider[] sources = argument is null ? [member] : [member, argument];
                Field(EntityOperation.WireName(member), member.PropertyType, sources, sources.Any(s => s.IsDefined(typeof(RequiredAttribute), true)), asQuery: bodiless);
            }
            // DATA-0170: a declared collection continues from the `next` of the page before, a page of at most its bound.
            if (operation.Keyset is not null)
            {
                Field(KoanWebConstants.Query.After, typeof(string), [], false, asQuery: true);
                properties[KoanWebConstants.Query.After]!["description"] = "Where the list continues: the 'next' of the page before. Left out, it starts at the beginning.";
                Field(KoanWebConstants.Query.Size, typeof(int), [], false, asQuery: true);
                properties[KoanWebConstants.Query.Size]!["description"] = $"The most rows the page holds, at most {PaginationPolicy.Of(operation.Pagination, pagination).MaxSize}.";
            }
            if (operation.Partitions is { } partitions && !properties.ContainsKey(KoanWebConstants.Query.Set))
            {
                Field(KoanWebConstants.Query.Set, typeof(string), [], false, asQuery: true);
                properties[KoanWebConstants.Query.Set]!["description"] = partitions.Any
                    ? "The partition to act in; left out, the entity's own rows."
                    : $"The partition to act in, one of {string.Join(", ", partitions.Names)}; left out, the entity's own rows.";
            }
        }

        foreach (var parameter in pattern.Parameters.Where(parameter => !properties.ContainsKey(parameter.Name)))
            Field(parameter.Name, typeof(string), [], IsRequired(parameter), asQuery: false);
        // A route value nothing describes is described by where it stands in the route.
        foreach (var parameter in pattern.Parameters)
            if (properties[parameter.Name] is JsonObject value && value["description"] is null)
                value["description"] = $"The {{{parameter.Name}}} of the address /{template.TrimStart('/')}, as a reading names it.";

        // Where the application reads by address, a route with values takes its address alone: one field that names what it acts on at once,
        // required where the route needs a value. A value sent by its route name is still read, and must agree with the address. The address
        // is the thing's own, as a reading returns it: the route up to its last value, so a verb's trailing words are never asked for.
        var takesAddress = addressed && pattern.Parameters.Count > 0 && !properties.ContainsKey(AddressReader.Field);
        if (takesAddress)
        {
            var segments = template.TrimStart('~').TrimStart('/').Split('/');
            var last = segments.Length - 1;
            if (pattern.PathSegments.Count == segments.Length)
                last = pattern.PathSegments.Select((segment, index) => (segment, index))
                    .Where(each => each.segment.Parts.Any(part => part is RoutePatternParameterPart)).Select(each => each.index).Last();
            var subject = string.Join('/', segments.Take(last + 1));
            foreach (var parameter in pattern.Parameters)
            {
                properties.Remove(parameter.Name);
                for (var i = required.Count - 1; i >= 0; i--)
                {
                    if (Execution.McpJson.TryGetStrictString(required[i], out var reqName)
                        && string.Equals(reqName, parameter.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        required.RemoveAt(i);
                    }
                }
            }
            properties[AddressReader.Field] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = $"The address of what this acts on, /{subject}, as a reading gives it: an absolute URL of this place, or its path."
            };
            if (pattern.Parameters.Any(IsRequired)) required.Add(AddressReader.Field);
        }

        // A route offers no rehearsal, because its effects are the action's and all it could ever say is that it cannot. One asked for anyway is still answered without running the action.
        var result = new JsonObject { ["type"] = "object", ["properties"] = properties };
        if (required.Count > 0) result["required"] = required;
        return (result, query, bodyField, takesAddress);
    }

    private static (JsonObject Schema, IReadOnlySet<string> Query, string? BodyField, bool TakesAddress) CommandInput(
        Type commandType,
        RoutePattern pattern,
        string template,
        bool addressed)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        var requiredNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var wireNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var nullability = new NullabilityInfoContext();

        void AddField(string clrName, string wireName, Type type, ICustomAttributeProvider[] sources, bool isRequired)
        {
            if (wireNames.ContainsKey(clrName) || wireNames.ContainsKey(wireName))
            {
                return;
            }

            var schema = McpCustomToolRegistry.BuildParameterSchema(type);
            var described = sources.SelectMany(s => s.GetCustomAttributes(typeof(DescriptionAttribute), true)).OfType<DescriptionAttribute>().FirstOrDefault()?.Description
                ?? sources.SelectMany(s => s.GetCustomAttributes(typeof(McpDescriptionAttribute), true)).OfType<McpDescriptionAttribute>().FirstOrDefault()?.Description;
            if (!string.IsNullOrWhiteSpace(described))
            {
                schema["description"] = described.Trim();
            }

            if (sources.SelectMany(s => s.GetCustomAttributes(typeof(AllowedValuesAttribute), true)).OfType<AllowedValuesAttribute>().FirstOrDefault() is { } allowed)
            {
                schema["enum"] = new JsonArray(allowed.Values.OfType<object>()
                    .Select(value => (JsonNode?)(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? ""))
                    .ToArray());
            }

            properties[wireName] = schema;
            wireNames[clrName] = wireName;
            wireNames[wireName] = wireName;

            if (isRequired && requiredNames.Add(wireName))
            {
                required.Add(wireName);
            }
        }

        var constructor = commandType.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Where(c =>
            {
                var ps = c.GetParameters();
                return !(ps.Length == 1 && ps[0].ParameterType == commandType);
            })
            .OrderByDescending(c => c.GetParameters().Length)
            .FirstOrDefault();

        var ctorParams = constructor?.GetParameters() ?? [];

        foreach (var property in commandType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length != 0) continue;

            var argument = ctorParams.FirstOrDefault(p => string.Equals(p.Name, property.Name, StringComparison.OrdinalIgnoreCase));
            if (!property.CanWrite && argument is null) continue;

            ICustomAttributeProvider[] sources = argument is null ? [property] : [property, argument];
            var wireName = sources.SelectMany(s => s.GetCustomAttributes(true)).OfType<IModelNameProvider>()
                .FirstOrDefault(n => n.Name is { Length: > 0 })?.Name
                ?? property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name
                ?? Camel(property.Name);

            var isRequired = sources.Any(s => s.IsDefined(typeof(RequiredAttribute), true))
                || property.IsDefined(typeof(System.Runtime.CompilerServices.RequiredMemberAttribute), false)
                || (argument is not null
                    && !argument.HasDefaultValue
                    && Nullable.GetUnderlyingType(argument.ParameterType) is null
                    && nullability.Create(argument).ReadState != NullabilityState.Nullable);

            AddField(property.Name, wireName, property.PropertyType, sources, isRequired);
        }

        foreach (var param in ctorParams)
        {
            if (string.IsNullOrWhiteSpace(param.Name)) continue;
            if (wireNames.ContainsKey(param.Name)) continue;

            var wireName = param.GetCustomAttributes(true).OfType<IModelNameProvider>()
                .FirstOrDefault(n => n.Name is { Length: > 0 })?.Name
                ?? Camel(param.Name);
            var isRequired = param.IsDefined(typeof(RequiredAttribute), true)
                || (!param.HasDefaultValue
                    && Nullable.GetUnderlyingType(param.ParameterType) is null
                    && nullability.Create(param).ReadState != NullabilityState.Nullable);

            AddField(param.Name, wireName, param.ParameterType, [param], isRequired);
        }

        foreach (var parameter in pattern.Parameters)
        {
            if (wireNames.TryGetValue(parameter.Name, out var existingWireName))
            {
                if (IsRequired(parameter) && requiredNames.Add(existingWireName))
                {
                    required.Add(existingWireName);
                }

                if (properties[existingWireName] is JsonObject existingSchema && existingSchema["description"] is null)
                {
                    existingSchema["description"] = $"The {{{parameter.Name}}} of the address /{template.TrimStart('/')}, as a reading names it.";
                }
            }
            else
            {
                AddField(parameter.Name, parameter.Name, typeof(string), [], IsRequired(parameter));
                if (properties[parameter.Name] is JsonObject addedSchema && addedSchema["description"] is null)
                {
                    addedSchema["description"] = $"The {{{parameter.Name}}} of the address /{template.TrimStart('/')}, as a reading names it.";
                }
            }
        }

        var takesAddress = addressed && pattern.Parameters.Count > 0 && !wireNames.ContainsKey(AddressReader.Field);
        if (takesAddress)
        {
            var segments = template.TrimStart('~').TrimStart('/').Split('/');
            var last = segments.Length - 1;
            if (pattern.PathSegments.Count == segments.Length)
                last = pattern.PathSegments.Select((segment, index) => (segment, index))
                    .Where(each => each.segment.Parts.Any(part => part is RoutePatternParameterPart)).Select(each => each.index).Last();
            var subject = string.Join('/', segments.Take(last + 1));
            foreach (var parameter in pattern.Parameters)
            {
                Execution.McpJson.RemoveCaseInsensitive(properties, parameter.Name);
                for (var i = required.Count - 1; i >= 0; i--)
                {
                    if (Execution.McpJson.TryGetStrictString(required[i], out var reqName)
                        && string.Equals(reqName, parameter.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        required.RemoveAt(i);
                    }
                }
            }

            properties[AddressReader.Field] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = $"The address of what this acts on, /{subject}, as a reading gives it: an absolute URL of this place, or its path."
            };
            if (pattern.Parameters.Any(IsRequired)) required.Add(AddressReader.Field);
        }

        var result = new JsonObject { ["type"] = "object", ["properties"] = properties };
        if (required.Count > 0) result["required"] = required;
        return (result, new HashSet<string>(StringComparer.OrdinalIgnoreCase), null, takesAddress);
    }

    private static bool IsRequired(RoutePatternParameterPart parameter) => !parameter.IsOptional && parameter.Default is null;

    /// <summary>What MVC binds property by property rather than from one value.</summary>
    private static bool IsComplex(Type type)
        => !TypeDescriptor.GetConverter(Nullable.GetUnderlyingType(type) ?? type).CanConvertFrom(typeof(string))
           && (typeof(IDictionary).IsAssignableFrom(type) || !typeof(IEnumerable).IsAssignableFrom(type));

    private static string Camel(string name) => char.ToLowerInvariant(name[0]) + name[1..];
}
