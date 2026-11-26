using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Mcp;
using Koan.Web.Attributes;
using Koan.Web.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Koan.Mcp.Explorer.IntegrationTests;

/// <summary>Public entity — no <c>[Access]</c>, so allow-by-default (anonymous can see + call its verbs).</summary>
[McpEntity(Name = "trinket", Description = "A public trinket.", Exposure = McpExposureMode.Full)]
[StorageName("explorer_trinkets")]
public sealed class Trinket : Entity
{
    public string Label { get; set; } = "";
}

/// <summary>Door entity — every verb needs the <c>docs:read</c> scope (a non-role gate) and the entity is
/// <c>[Door]</c>, so an unscoped caller sees a disclosed <c>door</c> (with "requires scope:docs:read"), not a
/// silent wall. With the scope, the doors become callable verbs.</summary>
[McpEntity(Name = "docvault", Description = "Docs behind a scope.", Exposure = McpExposureMode.Full)]
[Access(all: "has:scope:docs:read")]
[Door]
[StorageName("explorer_docvaults")]
public sealed class DocVault : Entity
{
    public string Title { get; set; } = "";
}

/// <summary>Wall entity — every verb is ROLE-gated (<c>admin</c>). Even though it is denied, a role gate is NEVER
/// disclosed ("admin is a Wall") — the entity is omitted entirely from a non-admin caller's surface.</summary>
[McpEntity(Name = "adminlog", Description = "Admin-only log.", Exposure = McpExposureMode.Full)]
[Access(all: "is:admin")]
[StorageName("explorer_adminlogs")]
public sealed class AdminLog : Entity
{
    public string Message { get; set; } = "";
}

/// <summary>SEC-0015 — readable only from the local process (STDIO). A try-it call arrives over HTTP, so it is remote
/// whatever origin claim the signed-in principal carries.</summary>
[McpEntity(Name = "localnote", Description = "Local-only notes.", Exposure = McpExposureMode.Full)]
[Access(all: "origin:local")]
[StorageName("explorer_localnotes")]
public sealed class LocalNote : Entity
{
    public string Text { get; set; } = "";
}

/// <summary>A custom [McpTool] verb whose parameter carries a description (WEB-0072 P2 — proving the description
/// flows into the input schema).</summary>
public static class ExplorerTools
{
    [McpTool(Name = "echo_note", Description = "Echo a note back.")]
    public static string EchoNote([McpDescription("The note to echo back.")] string note) => "echo:" + note;
}

/// <summary>A custom <c>[Tool]</c> route action proving Explorer try-it routes through <c>McpRpcHandler</c>.</summary>
[Open("Explorer route-tool test endpoint.")]
public sealed class ExplorerRouteToolsController : ControllerBase
{
    [HttpGet("/explorer/ping")]
    [Tool(Name = "explorer_ping")]
    public IActionResult Ping([FromQuery] string? message = null) => Ok(new { pong = message ?? "ok" });
}
