using System.Reflection;
using System.Text.Json.Nodes;
using Koan.Web.Controllers;
using Koan.Web.Endpoints;

namespace Koan.Mcp;

public sealed record McpToolDefinition(
    string Name,
    string EntityName,
    EntityEndpointOperationKind Operation,
    JsonObject InputSchema,
    bool ReturnsCollection,
    bool IsMutation,
    string? Description,
    bool IsSemanticSearch = false,
    MethodInfo? ControllerAction = null,
    EntityOperation? ControllerOperation = null,
    MethodInfo? DomainMethod = null,
    bool IsSearch = false,
    string? TransitionVerb = null,
    string? TransitionAccess = null
);
