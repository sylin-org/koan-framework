using Koan.Core;

namespace Koan.Mcp.Explorer;

/// <summary>
/// WEB-0072 — options for the MCP Explorer console, bound from <c>Koan:Mcp:Explorer</c>.
/// </summary>
public sealed class McpExplorerOptions
{
    /// <summary>
    /// Whether the console + <c>{baseRoute}/map.json</c> + try-it endpoint are mounted. Unset, the host's posture
    /// decides: on in Development only, off in every other environment unless explicitly enabled. Disabled, the
    /// console HTML, the map and try-it all answer 404. Try-it also holds the MCP transport's Host and Origin guard.
    /// </summary>
    public bool? Enabled { get; set; }

    /// <summary>
    /// The role that unlocks the privileged access-map (god-view) outside Development. Null → the access map is
    /// Development-only (fail-closed in Production — it is never served to a caller without a configured admin gate).
    /// </summary>
    public string? AdminRole { get; set; }

    /// <summary>A scope that unlocks the privileged access-map outside Development (alternative to <see cref="AdminRole"/>).</summary>
    public string? AdminScope { get; set; }
}
