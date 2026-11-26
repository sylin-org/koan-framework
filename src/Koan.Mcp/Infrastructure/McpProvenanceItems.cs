using System.Collections.Generic;
using Koan.Core.Hosting.Bootstrap;
using Koan.Mcp.Options;

namespace Koan.Mcp.Infrastructure;

internal static class McpProvenanceItems
{
    private static readonly McpServerOptions Defaults = new();

    private static readonly IReadOnlyCollection<string> TransportConsumers = new[] { "Koan.Mcp.Server" };
    private static readonly IReadOnlyCollection<string> ExposureConsumers = new[] { "Koan.Mcp.Capabilities" };
    private static readonly IReadOnlyCollection<string> RoutingConsumers = new[] { "Koan.Mcp.Routing" };
    private static readonly IReadOnlyCollection<string> EntitiesConsumers = new[] { "Koan.Mcp.EntityRegistry" };

    internal static readonly ProvenanceItem EnableStdioTransport = new(
        ConfigurationConstants.FullKey(ConfigurationConstants.Keys.EnableStdioTransport),
        "Enable STDIO Transport",
        "Hosts the STDIO MCP transport within the current process.",
        DefaultValue: BoolString(Defaults.EnableStdioTransport),
        DefaultConsumers: TransportConsumers);

    internal static readonly ProvenanceItem EnableStreamableHttpTransport = new(
        ConfigurationConstants.FullKey(ConfigurationConstants.Keys.EnableStreamableHttpTransport),
        "Enable Streamable HTTP Transport",
        "Hosts the MCP Streamable HTTP transport.",
        DefaultValue: BoolString(Defaults.EnableStreamableHttpTransport),
        DefaultConsumers: TransportConsumers);

    internal static readonly ProvenanceItem RequireAuthentication = new(
        ConfigurationConstants.FullKey(ConfigurationConstants.Keys.RequireAuthentication),
        "Require Authentication",
        "Gates MCP HTTP endpoints behind authentication.",
        DefaultValue: BoolString(Defaults.RequireAuthentication),
        DefaultConsumers: TransportConsumers);

    internal static readonly ProvenanceItem HttpRoute = new(
        ConfigurationConstants.FullKey(ConfigurationConstants.Keys.HttpRoute),
        "HTTP Route",
        "Base route for MCP HTTP endpoints.",
        DefaultValue: Defaults.HttpRoute,
        DefaultConsumers: RoutingConsumers);

    internal static readonly ProvenanceItem PublishCapabilityEndpoint = new(
        ConfigurationConstants.FullKey(ConfigurationConstants.Keys.PublishCapabilityEndpoint),
        "Publish Capability Endpoint",
        "Exposes the MCP capability discovery endpoint.",
        DefaultValue: BoolString(Defaults.PublishCapabilityEndpoint),
        DefaultConsumers: ExposureConsumers);

    internal static readonly ProvenanceItem AllowedEntities = new(
        ConfigurationConstants.FullKey(ConfigurationConstants.Keys.AllowedEntities),
        "Allowed Entities",
        "Explicit allow-list for MCP entities exposed to clients.",
        DefaultValue: FormatList(Defaults.AllowedEntities),
        DefaultConsumers: EntitiesConsumers);

    internal static readonly ProvenanceItem DeniedEntities = new(
        ConfigurationConstants.FullKey(ConfigurationConstants.Keys.DeniedEntities),
        "Denied Entities",
        "Entities filtered from exposure even if registered.",
        DefaultValue: FormatList(Defaults.DeniedEntities),
        DefaultConsumers: EntitiesConsumers);

    internal static readonly ProvenanceItem ExposureMode = new(
        ConfigurationConstants.FullKey(ConfigurationConstants.Keys.Exposure),
        "Exposure Mode",
        "Controls which MCP capabilities are exposed (Auto, None, Tools, Full).",
        DefaultValue: Defaults.Exposure?.ToString() ?? "Auto",
        DefaultConsumers: ExposureConsumers);

    private static string BoolString(bool value) => value ? "true" : "false";

    private static string FormatList(IEnumerable<string> items)
    {
        if (items is null)
        {
            return "(none)";
        }

        var buffer = new List<string>();
        foreach (var item in items)
        {
            var value = (item ?? "").Trim();
            if (value.Length > 0)
            {
                buffer.Add(value);
            }
        }

        return buffer.Count == 0 ? "(none)" : string.Join(", ", buffer);
    }
}
