namespace Koan.Mcp;

/// <summary>
/// Defines how MCP capabilities are exposed to clients.
/// </summary>
public enum McpExposureMode
{
    /// <summary>
    /// Automatically detect client capabilities and adapt (defaults to Full).
    /// </summary>
    Auto = 0,

    /// <summary>
    /// Expose no MCP tools (resources and protocol handshake only).
    /// </summary>
    None = 1,

    /// <summary>
    /// Expose governed entity tools and custom verbs.
    /// </summary>
    Tools = 2,

    /// <summary>
    /// Expose the full MCP tool surface.
    /// </summary>
    Full = 3
}
