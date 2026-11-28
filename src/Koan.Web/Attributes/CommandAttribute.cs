using Microsoft.AspNetCore.Http;

namespace Koan.Web.Attributes;

/// <summary>
/// DATA-0177: projects a <c>Koan.Data.Core.Commands.ICommand&lt;TResult&gt;</c> directly as a controller-backed
/// REST endpoint (and as an MCP tool when paired with <c>[Tool]</c>, <c>[Mcp]</c>, <c>[McpEntity]</c>, or <c>[McpTool]</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class CommandAttribute : Attribute
{
    public CommandAttribute(string route)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(route);
        var trimmed = route.Trim();

        var space = trimmed.IndexOfAny([' ', '\t']);
        if (space > 0)
        {
            var verb = trimmed[..space].Trim().ToUpperInvariant();
            var rest = trimmed[(space + 1)..].Trim();
            if (string.IsNullOrWhiteSpace(rest))
            {
                throw new ArgumentException($"[Command(\"{route}\")] must include a route template after '{verb}'.", nameof(route));
            }

            if (verb is not ("POST" or "PUT" or "PATCH" or "DELETE"))
            {
                throw new ArgumentException(
                    $"[Command(\"{route}\")] uses unsupported HTTP method '{verb}'. Supported methods are POST, PUT, PATCH, and DELETE.",
                    nameof(route));
            }

            HttpMethod = verb;
            Route = rest;
        }
        else
        {
            HttpMethod = HttpMethods.Post;
            Route = trimmed;
        }
    }

    /// <summary>The route template (for example <c>"/api/orders/{OrderId}/refund"</c> or <c>"api/transfers"</c>).</summary>
    public string Route { get; }

    /// <summary>The HTTP method (<c>POST</c>, <c>PUT</c>, <c>PATCH</c>, or <c>DELETE</c>; defaults to <c>POST</c>).</summary>
    public string HttpMethod { get; }

    /// <summary>When <c>true</c>, executes via <c>Send(ct)</c> (strict single-store hold) instead of <c>SendPortable(ct)</c>. Default is <c>false</c>.</summary>
    public bool StrictHold { get; set; } = false;

    /// <summary>HTTP status code returned when the command returns <c>Outcome.Done</c>. Defaults to <c>200 OK</c>.</summary>
    public int SuccessStatusCode { get; set; } = StatusCodes.Status200OK;

    /// <summary>TTL in seconds for <c>Idempotency-Key</c> replay entries. Defaults to 86400 (24 hours).</summary>
    public int IdempotencyTtlSeconds { get; set; } = 86400;
}
