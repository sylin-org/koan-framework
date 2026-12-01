namespace Koan.Mcp.Execution;

/// <summary>
/// Centralized error code constants for MCP tool execution and shared endpoint refusals.
/// </summary>
public static class McpErrorCodes
{
    public const string InvalidPayload = "invalid_payload";
    public const string ExecutionError = "execution_error";
    public const string ToolNotFound = "tool_not_found";
    public const string ServiceUnavailable = "service_unavailable";
    public const string Unauthenticated = "unauthenticated";
    public const string Forbidden = "forbidden";
    public const string NotFound = "not_found";
    public const string Rejected = "rejected";
    public const string ExposureMode = "exposure_mode";

    /// <summary>The Entity is read-only on its route, so its write tools are not available (DATA-0183).</summary>
    public const string ReadOnly = "read_only";
}
