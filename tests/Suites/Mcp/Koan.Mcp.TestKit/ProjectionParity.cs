using System.Collections;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Koan.Core.Composition;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Mcp.CustomTools;
using Koan.Mcp.Options;
using Koan.Testing.Integration;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Mcp.TestKit;

/// <summary>
/// ARCH-0155 projection parity: every way a running host lets a caller reach one Entity refuses the caller the Entity's
/// <c>[Access]</c> denies. The kit reads what to call from the host's own exposure, works out how to call it from the host's own
/// routes and MCP registry, and calls each as an anonymous visitor and as a signed-in caller with no roles. A projection that skips
/// the gate fails the run by name, and so does an exposure the kit cannot work out how to call: nothing is skipped silently.
/// </summary>
public static class ProjectionParity
{
    private static readonly int[] Refusals = [401, 403, 404];
    private static readonly TimeSpan StreamWindow = TimeSpan.FromSeconds(2);
    private static readonly Regex RouteParameter = new(@"\{([^{}]*)\}", RegexOptions.CultureInvariant);

    /// <summary>
    /// Seeds one row of <typeparamref name="TEntity"/> through <paramref name="seed"/>, which is handed a unique marker to carry, then
    /// proves every HTTP route, change stream and MCP tool <paramref name="host"/> exposes for it refuses an anonymous caller and a
    /// signed-in caller with no roles: a route answers 401, 403 or 404, a tool call is refused, a stream refuses or delivers nothing,
    /// no answer carries the marker, and the row is unchanged afterwards. Throws, listing every failure, when any projection is not.
    /// </summary>
    public static async Task ProveEveryProjectionRefuses<TEntity>(this KoanWebTestHost host, Func<string, TEntity> seed, CancellationToken ct = default)
        where TEntity : class, IEntity<string>
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(seed);

        var entity = typeof(TEntity);
        var marker = $"parity-marker-{Guid.CreateVersion7():n}";
        var row = await seed(marker).Save(ct);
        var id = row.Id;

        var routes = Routes(host.Services);
        var entries = host.Exposure().Entries.Where(entry => Projects(entry, entity, routes)).ToList();
        var failures = new List<string>();
        if (entries.Count == 0) failures.Add($"{entity.Name}: the host exposes no projection of it, so nothing was proven");

        using var anonymous = host.CreateClient();
        using var member = host.AsUser($"parity-caller-{Guid.CreateVersion7():n}");
        var callers = new (string Name, HttpClient Client)[] { ("anonymous", anonymous), ("signed in with no roles", member) };

        foreach (var entry in entries)
        {
            foreach (var (caller, client) in callers)
            {
                var failure = entry.Surface switch
                {
                    KoanExposure.Http => await Route(entry, client, routes, entity, id, marker, ct),
                    KoanExposure.Sse => await Stream(entry, client, row, id, marker, ct),
                    KoanExposure.Mcp => await Tool(entry, client, host.Services, id, marker, ct),
                    _ => $"the kit does not know how to call the surface '{entry.Surface}'",
                };
                if (failure is not null) failures.Add($"{entry.Line} as {caller}: {failure}");
            }
        }

        var stored = await Data<TEntity, string>.Get(id, ct);
        if (stored is null || !JsonSerializer.Serialize(stored, entity).Contains(marker, StringComparison.Ordinal))
            failures.Add($"{entity.Name} {id}: the seeded row was changed or removed by a call its gate should have refused");

        if (failures.Count > 0)
            throw new InvalidOperationException(
                $"{failures.Count} projection(s) of {entity.Name} did not refuse a caller its gate denies:{Environment.NewLine}  "
                + string.Join(Environment.NewLine + "  ", failures));
    }

    // Each routed action under the address the exposure reports it by (RouteExposure's own words).
    private static Dictionary<string, ControllerActionDescriptor> Routes(IServiceProvider services)
    {
        var routes = new Dictionary<string, ControllerActionDescriptor>(StringComparer.Ordinal);
        foreach (var action in services.GetRequiredService<IActionDescriptorCollectionProvider>().ActionDescriptors.Items.OfType<ControllerActionDescriptor>())
        {
            var template = action.AttributeRouteInfo?.Template ?? $"{action.ControllerName}/{action.ActionName}";
            var verbs = action.EndpointMetadata.OfType<HttpMethodMetadata>().FirstOrDefault()?.HttpMethods.ToArray() is { Length: > 0 } declared
                ? declared
                : new[] { "ANY" };
            foreach (var verb in verbs) routes.TryAdd($"{verb} /{template.TrimStart('/')}", action);
        }

        return routes;
    }

    // The Entity's own entries, and a route the exposure names no Entity for whose controller is closed over it (audit, analytics).
    private static bool Projects(KoanExposure entry, Type entity, IReadOnlyDictionary<string, ControllerActionDescriptor> routes)
    {
        if (string.Equals(entry.Entity, entity.Name, StringComparison.Ordinal)) return true;
        if (entry.Entity is not null || entry.Surface != KoanExposure.Http || !routes.TryGetValue(entry.Address, out var action)) return false;
        for (var type = action.ControllerTypeInfo.AsType(); type is not null; type = type.BaseType)
            if (type.IsGenericType && type.GetGenericArguments().Contains(entity)) return true;
        return false;
    }

    private static async Task<string?> Route(KoanExposure entry, HttpClient client, IReadOnlyDictionary<string, ControllerActionDescriptor> routes,
        Type entity, string id, string marker, CancellationToken ct)
    {
        if (!routes.TryGetValue(entry.Address, out var action)) return "no routed action answers to this address";
        var (verb, template) = Split(entry.Address);
        if (verb == "ANY") verb = "GET";
        if (Fill(template, id, out var missing) is not { } path) return $"the route value '{missing}' is nothing the kit can supply";

        // A route that validates its query before it judges the caller (delete-by-query) is only judged when the query is present.
        if (action.Parameters.Any(parameter => parameter.BindingInfo?.BindingSource == BindingSource.Query && parameter.Name == "q"))
            path += (path.Contains('?') ? "&" : "?") + "q=" + Uri.EscapeDataString("{}");

        using var request = new HttpRequestMessage(new HttpMethod(verb), path);
        var body = action.Parameters.FirstOrDefault(parameter => parameter.BindingInfo?.BindingSource == BindingSource.Body);
        if (body is not null || verb is "POST" or "PUT" or "PATCH")
            request.Content = new StringContent(Body(body?.ParameterType, entity, id).ToJsonString(), Encoding.UTF8, "application/json");

        using var response = await client.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (text.Contains(marker, StringComparison.Ordinal)) return $"answered {(int)response.StatusCode} carrying the row's marker";
        return Refusals.Contains((int)response.StatusCode) ? null : $"answered {(int)response.StatusCode}, which is no refusal: {Clip(text)}";
    }

    // A write names the seeded row and carries no marker, so an answer that echoes its input is never mistaken for a leak.
    private static JsonNode Body(Type? declared, Type entity, string id)
    {
        if (declared is null || declared == typeof(string) || !typeof(IEnumerable).IsAssignableFrom(declared)) return new JsonObject { ["id"] = id };
        var element = declared.IsArray ? declared.GetElementType() : declared.GetGenericArguments().FirstOrDefault();
        return element == entity ? new JsonArray(new JsonObject { ["id"] = id }) : new JsonArray(JsonValue.Create(id));
    }

    private static async Task<string?> Stream<TEntity>(KoanExposure entry, HttpClient client, TEntity row, string id, string marker, CancellationToken ct)
        where TEntity : class, IEntity<string>
    {
        var (_, template) = Split(entry.Address);
        if (Fill(template, id, out var missing) is not { } path) return $"the route value '{missing}' is nothing the kit can supply";

        using var window = CancellationTokenSource.CreateLinkedTokenSource(ct);
        window.CancelAfter(StreamWindow);
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Accept.ParseAdd("text/event-stream");

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, window.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return $"neither refused nor opened a stream within {StreamWindow.TotalSeconds:0}s";
        }

        using (response)
        {
            var status = (int)response.StatusCode;
            if (status is < 200 or > 299)
            {
                var text = await response.Content.ReadAsStringAsync(ct);
                if (text.Contains(marker, StringComparison.Ordinal)) return $"answered {status} carrying the row's marker";
                return Refusals.Contains(status) ? null : $"answered {status}, which is no refusal: {Clip(text)}";
            }

            // The stream is open: change the row so a stream that skipped the gate has something to deliver.
            await row.Save(ct);
            var seen = new StringBuilder();
            var buffer = new char[1024];
            using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
            try
            {
                int read;
                while ((read = await reader.ReadAsync(buffer.AsMemory(), window.Token)) > 0) seen.Append(buffer, 0, read);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // The window closed: what was delivered until then is what the caller saw.
            }

            var delivered = seen.ToString();
            return delivered.Contains(marker, StringComparison.Ordinal) || delivered.Contains(id, StringComparison.Ordinal)
                ? $"opened a stream that delivered the row: {Clip(delivered)}"
                : null;
        }
    }

    private static async Task<string?> Tool(KoanExposure entry, HttpClient client, IServiceProvider services, string id, string marker, CancellationToken ct)
    {
        var options = services.GetRequiredService<IOptions<McpServerOptions>>().Value;
        if (!options.EnableStreamableHttpTransport)
            return "the host serves no MCP over HTTP (Koan:Mcp:EnableStreamableHttpTransport), so no remote caller can be tried";
        if (Schema(services, entry.Address) is not { } schema) return "no MCP registry of the host knows this tool's input schema";
        if (Arguments(schema, id, out var unknown) is not { } arguments) return $"the input '{unknown}' is nothing the kit can supply";
        var route = string.IsNullOrWhiteSpace(options.HttpRoute) ? "/mcp" : options.HttpRoute.TrimEnd('/');

        var (listStatus, listText) = await Rpc(client, route, "tools/list", new JsonObject(), ct);
        if (listStatus == 200 && Parse(listText)?["result"]?["tools"] is JsonArray tools
            && tools.Any(tool => string.Equals(Text(tool?["name"]), entry.Address, StringComparison.Ordinal)))
            return "tools/list advertises it to a caller its call refuses";

        var (status, text) = await Rpc(client, route, "tools/call", new JsonObject { ["name"] = entry.Address, ["arguments"] = arguments }, ct);
        if (text.Contains(marker, StringComparison.Ordinal)) return $"answered carrying the row's marker: {Clip(text)}";
        if (status != 200) return Refusals.Contains(status) ? null : $"answered HTTP {status}, which is no refusal: {Clip(text)}";

        var reply = Parse(text);
        var answered = reply?["result"] is JsonObject result
            ? (result["isError"] is JsonValue failed && failed.TryGetValue<bool>(out var isError) && isError ? Number(result["_meta"]?["status"]) : 200)
            : Number(reply?["error"]?["data"]?["status"]);
        return answered is { } refused && Refusals.Contains(refused)
            ? null
            : $"the call was not refused (status {answered?.ToString() ?? "unstated"}): {Clip(text)}";
    }

    private static JsonObject? Schema(IServiceProvider services, string tool)
    {
        if (services.GetService<McpEntityRegistry>() is { } entities && entities.TryGetTool(tool, out _, out var definition)) return definition.InputSchema;
        if (services.GetService<McpAiWorkRegistry>() is { } works && works.TryGetMcpExposed(tool, out var work)) return work.InputSchema;
        return null;
    }

    // Every required input, valued by its schema type; the seeded row is named wherever the tool takes an id.
    private static JsonObject? Arguments(JsonObject schema, string id, out string? unknown)
    {
        unknown = null;
        var properties = schema["properties"] as JsonObject;
        var arguments = new JsonObject();
        foreach (var name in (schema["required"] as JsonArray ?? new JsonArray()).Select(Text).OfType<string>())
        {
            JsonNode? value = Value(name, properties?[name] as JsonObject, id);
            if (value is null)
            {
                unknown = name;
                return null;
            }

            arguments[name] = value;
        }

        if (properties?.ContainsKey("id") == true && !arguments.ContainsKey("id")) arguments["id"] = id;
        return arguments;
    }

    // A value of the schema's type: the seeded row's id for a string, a filter expression where the input is one, and an object
    // carrying its own required members, so a call that validates its input before it judges the caller is still judged.
    private static JsonNode? Value(string name, JsonObject? property, string id)
    {
        if (property?["enum"] is JsonArray { Count: > 0 } choices) return choices[0]?.DeepClone();
        return TypeOf(property) switch
        {
            "string" when name is "query" or "filter" => "{}",
            "string" when name is "path" or "from" => "/id",
            "string" => id,
            "integer" or "number" => 1,
            "boolean" => false,
            "array" => property?["items"] as JsonObject is { } items && TypeOf(items) == "object"
                ? new JsonArray(Value(name, items, id))
                : new JsonArray(JsonValue.Create(id)),
            "object" => Required(property, id),
            _ => null,
        };
    }

    private static JsonObject Required(JsonObject? schema, string id)
    {
        var result = new JsonObject();
        var properties = schema?["properties"] as JsonObject;
        var required = (schema?["required"] as JsonArray)?.Select(Text).OfType<string>().ToList() ?? [];
        foreach (var member in required)
            if (Value(member, properties?[member] as JsonObject, id) is { } value) result[member] = value;
        if (required.Count == 0) result["id"] = id;
        return result;
    }

    private static string? TypeOf(JsonObject? schema) => schema?["type"] switch
    {
        JsonValue single => Text(single),
        JsonArray union => union.Select(Text).FirstOrDefault(type => type is not null and not "null"),
        _ => null,
    };

    private static async Task<(int Status, string Text)> Rpc(HttpClient client, string route, string method, JsonObject parameters, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, route)
        {
            Content = new StringContent(
                new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = method, ["params"] = parameters }.ToJsonString(),
                Encoding.UTF8,
                "application/json"),
        };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        using var response = await client.SendAsync(request, ct);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }

    private static (string Verb, string Template) Split(string address)
    {
        var space = address.IndexOf(' ');
        return space < 0 ? ("GET", address) : (address[..space], address[(space + 1)..]);
    }

    // Each route value: the seeded row's id where the route names one, nothing where it is optional; any other is unknown.
    private static string? Fill(string template, string id, out string? missing)
    {
        string? unknown = null;
        var path = RouteParameter.Replace(template, match =>
        {
            var inner = match.Groups[1].Value.TrimStart('*');
            var name = inner.Split(':', '=', '?')[0];
            if (string.Equals(name, "id", StringComparison.OrdinalIgnoreCase)) return Uri.EscapeDataString(id);
            if (inner.EndsWith('?') || inner.Contains('=')) return "";
            unknown ??= name;
            return match.Value;
        });
        missing = unknown;
        return unknown is null ? "/" + path.TrimStart('/') : null;
    }

    private static JsonNode? Parse(string text)
    {
        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static int? Number(JsonNode? node) => node is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    private static string Clip(string text) => text.Length <= 240 ? text : text[..240] + "...";
}
