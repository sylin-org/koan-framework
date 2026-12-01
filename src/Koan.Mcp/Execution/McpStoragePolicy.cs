using Koan.Data.Core;

namespace Koan.Mcp.Execution;

/// <summary>
/// DATA-0183: the MCP projection of an Entity's storage policy. A read-only Entity offers no write tool: listings omit
/// its mutation tools for every caller, STDIO included, and a direct call to one is refused before any binding. The
/// decision is <see cref="EntityStoragePolicies.For"/>, the one the data pipeline enforces; it constructs no repository,
/// so answering <c>tools/list</c> never activates an Entity's route.
/// </summary>
internal static class McpStoragePolicy
{
    /// <summary>True when <paramref name="tool"/> writes and the Entity is read-only on its active route.</summary>
    public static bool Hides(McpEntityRegistration registration, McpToolDefinition tool)
        => tool.IsMutation && EntityStoragePolicies.For(registration.EntityType).ReadOnly;

    /// <summary>The corrective refusal a direct call to a hidden tool answers (DATA-0183 RO4).</summary>
    public static string Refusal(McpEntityRegistration registration, McpToolDefinition tool)
        => $"{registration.EntityType.Name} is read-only on its route; '{tool.Name}' is not available.";
}
