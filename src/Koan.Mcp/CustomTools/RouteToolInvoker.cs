using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Mcp.Execution;
using Koan.Mcp.Hosting;
using Koan.Web.Controllers;
using Koan.Web.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Extensions;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;

namespace Koan.Mcp.CustomTools;

/// <summary>
/// A tool call as a request (ARCH-0141): the arguments become a path, a query and a JSON body, and Koan.Web's pipeline answers it through the
/// application's whole pipeline as the caller of the request in hand (ARCH-0144): routing, authentication, authorization, the limiter, its own
/// middleware, the filters, the action. Nothing here decides what a route would. A value for the path or the query is the type the route
/// takes, or refused on its field; where the application reads by address, an <c>address</c> names the route's values at once (AI-0042).
/// Every answer is the edge's one mapping (<see cref="ToolAnswers"/>).
/// </summary>
internal sealed class RouteToolInvoker(KoanWebPipeline pipeline, KoanWebBaseUrl baseUrl, IHttpContextAccessor accessor, ILogger<RouteToolInvoker> logger)
{
    public async Task<McpRpcHandler.CallToolResult> Invoke(McpCustomTool tool, JsonObject? arguments, ClaimsPrincipal? user, CancellationToken ct)
    {
        var route = tool.Route ?? throw new ArgumentException($"{tool.Name} has no route.", nameof(tool));
        var writes = !HttpMethods.IsGet(route.HttpMethod) && !HttpMethods.IsHead(route.HttpMethod);
        var fields = arguments?.DeepClone() as JsonObject ?? new JsonObject();
        McpJson.RemoveCaseInsensitive(fields, McpDryRun.ArgumentName);
        var types = tool.InputSchema["properties"] as JsonObject;

        // An address names the route's values, and its query the query's; a value named beside it is its own, and must agree.
        Dictionary<string, string>? named = null;
        Dictionary<string, Microsoft.Extensions.Primitives.StringValues>? asked = null;
        if (route.TakesAddress
            && McpJson.TryGetProperty(fields, AddressReader.Field, out var givenKey, out var given)
            && given is not null
            && given.GetValueKind() != JsonValueKind.Null)
        {
            fields.Remove(givenKey);
            if (!McpJson.TryGetStrictString(given, out var addressText) || addressText is null)
                return ToolAnswers.Invalid(tool.Name, AddressReader.Field, "An address is a string.", writes);
            if (!Addresses.TryLocal(addressText, accessor.HttpContext, baseUrl, out var local, out var refusal))
                return ToolAnswers.Invalid(tool.Name, AddressReader.Field, refusal, writes);
            var split = local.IndexOf('?');
            named = Match(route.Pattern, split < 0 ? local : local[..split]);
            if (named is null)
                return ToolAnswers.Invalid(tool.Name, AddressReader.Field, $"'{addressText}' names nothing {tool.Name} acts on, which is an address such as /{route.Pattern.RawText?.TrimStart('/')}.", writes);
            if (split >= 0) asked = QueryHelpers.ParseQuery(local[split..]);
            foreach (var (name, value) in named)
                if (McpJson.TryGetProperty(fields, name, out _, out var also) && Text(also) is { } stated && stated != value)
                    return ToolAnswers.Invalid(tool.Name, name, $"The address names {value}, and this says {stated}.", writes);
        }

        var path = new StringBuilder();
        foreach (var segment in route.Pattern.PathSegments)
        {
            var text = new StringBuilder();
            foreach (var part in segment.Parts)
            {
                if (part is RoutePatternLiteralPart literal) text.Append(literal.Content);
                else if (part is RoutePatternSeparatorPart separator) text.Append(separator.Content);
                else if (part is RoutePatternParameterPart parameter)
                {
                    if (Wrong(fields, parameter.Name, types) is { } wrong) return ToolAnswers.Invalid(tool.Name, parameter.Name, wrong, writes);
                    var value = Take(fields, parameter.Name) ?? (named?.GetValueOrDefault(parameter.Name) is { Length: > 0 } fromAddress ? fromAddress : null) ?? parameter.Default?.ToString();
                    if (value is null)
                    {
                        if (!parameter.IsOptional) return ToolAnswers.Invalid(tool.Name, parameter.Name, "A value is required.", writes);
                        continue;
                    }

                    // HTTP resolves a dot segment before any route sees it, so no action is ever told one.
                    string[] pieces = parameter.IsCatchAll ? value.Split('/') : [value];
                    if (pieces.Any(piece => piece is "." or ".."))
                        return ToolAnswers.Refused(tool.Name, new Problem(StatusCodes.Status404NotFound, Answers.Nothing), writes);
                    text.Append(string.Join('/', pieces.Select(Uri.EscapeDataString)));
                }
            }

            if (text.Length > 0) path.Append('/').Append(text);
        }

        var query = new QueryBuilder();
        foreach (var name in route.QueryFields)
        {
            if (McpJson.TryGetProperty(fields, name, out var tokenKey, out var token))
            {
                if (Wrong(fields, name, types) is { } wrong) return ToolAnswers.Invalid(tool.Name, name, wrong, writes);
                if (token is JsonArray many)
                {
                    foreach (var item in many) query.Add(name, Text(item) ?? "");
                }
                else
                {
                    query.Add(name, Text(token) ?? "");
                }
                fields.Remove(tokenKey);
            }
            else if (asked?.FirstOrDefault(pair => string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase)) is { Key: not null } pair)
                foreach (var item in pair.Value) query.Add(name, item ?? "");
        }

        JsonNode? content = route.BodyField is { } whole ? McpJson.TryGet(fields, whole) : fields;
        var body = content is null ? [] : Encoding.UTF8.GetBytes(McpJson.ToCompactJson(content));
        if (route.Action.EndpointMetadata.OfType<IRequestSizeLimitMetadata>().LastOrDefault()?.MaxRequestBodySize is { } limit && body.Length > limit)
            return ToolAnswers.Refused(tool.Name, new Problem(StatusCodes.Status413PayloadTooLarge, $"The arguments are larger than the {limit} bytes this takes."), writes);

        var request = new InProcessRequest(route.HttpMethod, (path.Length > 0 ? path.ToString() : "/") + query.ToQueryString()) { Body = writes ? body : default, Principal = user };
        request.Headers.Accept = "application/json";
        if (writes) request.Headers.ContentType = "application/json";
        request.Features.Set(route);
        foreach (var name in AddressReader.Transport) request.Withheld.Add(name);

        try
        {
            return ToolAnswers.Of(tool.Name, await pipeline.Send(request, ct).ConfigureAwait(false), writes);
        }
        catch (Exception failure) when (!ct.IsCancellationRequested)
        {
            logger.LogError(failure, "The route of tool {Tool} failed.", tool.Name);
            return ToolAnswers.Refused(tool.Name, new Problem(StatusCodes.Status500InternalServerError, "It failed."), writes);
        }
    }

    /// <summary>The route's values an address names: its segments matched against the route's from the start, a literal by itself and a
    /// value taking one segment, a catch-all the rest. What the route has past the address may be only its own words or values it can do
    /// without, so the address of a Topic names where a reply to it is sent.</summary>
    private static Dictionary<string, string>? Match(RoutePattern pattern, string path)
    {
        var given = path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToArray();
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var at = 0;
        foreach (var segment in pattern.PathSegments)
        {
            if (segment.Parts.Count != 1) return null;
            var part = segment.Parts[0];
            if (at >= given.Length)
            {
                if (part is RoutePatternLiteralPart || part is RoutePatternParameterPart { IsOptional: true } or RoutePatternParameterPart { IsCatchAll: true }
                    || part is RoutePatternParameterPart { Default: not null }) continue;
                return null;
            }

            switch (part)
            {
                case RoutePatternLiteralPart literal when string.Equals(literal.Content, given[at], StringComparison.OrdinalIgnoreCase):
                    at++;
                    break;
                case RoutePatternParameterPart { IsCatchAll: true } rest:
                    values[rest.Name] = string.Join('/', given[at..]);
                    at = given.Length;
                    break;
                case RoutePatternParameterPart parameter:
                    values[parameter.Name] = given[at++];
                    break;
                default:
                    return null;
            }
        }

        return at == given.Length ? values : null;
    }

    /// <summary>What a value for the path or the query is refused for, where it is not the type its schema says the route takes.</summary>
    private static string? Wrong(JsonObject fields, string name, JsonObject? types)
    {
        if (!McpJson.TryGetProperty(fields, name, out var actualName, out var token)
            || token is null
            || token.GetValueKind() == JsonValueKind.Null)
        {
            return null;
        }

        var expectedType = (McpJson.TryGet(types, actualName) as JsonObject)?["type"];
        var kind = token.GetValueKind();
        return McpJson.AsString(expectedType) switch
        {
            "string" when kind != JsonValueKind.String => "A string is expected here.",
            "integer" when kind != JsonValueKind.Number || token is not JsonValue jv || !IsWholeNumber(jv) => "A whole number is expected here.",
            "number" when kind != JsonValueKind.Number => "A number is expected here.",
            "boolean" when kind is not (JsonValueKind.True or JsonValueKind.False) => "True or false is expected here.",
            "array" => null,
            _ when kind is JsonValueKind.Object or JsonValueKind.Array => "One value is expected here.",
            _ => null,
        };
    }

    private static bool IsWholeNumber(JsonValue jv)
        => jv.TryGetValue<long>(out _) || jv.TryGetValue<ulong>(out _)
           || (jv.TryGetValue<decimal>(out var dec) && dec == decimal.Truncate(dec));

    private static string? Take(JsonObject fields, string name)
    {
        if (!McpJson.TryGetProperty(fields, name, out var actualKey, out var token)) return null;
        fields.Remove(actualKey);
        return Text(token) is { Length: > 0 } text ? text : null;
    }

    private static string? Text(JsonNode? token)
    {
        if (token is null) return null;
        return token.GetValueKind() switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.String => token.GetValue<string>(),
            _ => McpJson.ToCompactJson(token),
        };
    }
}
