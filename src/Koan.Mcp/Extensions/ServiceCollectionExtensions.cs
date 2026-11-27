using System;
using Koan.Mcp.Diagnostics;
using Koan.Mcp.Execution;
using Koan.Mcp.Hosting;
using Koan.Mcp.Infrastructure;
using Koan.Mcp.Options;
using Koan.Mcp.Schema;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Koan.Mcp.Initialization;

internal static class McpServiceRegistration
{
    internal static IServiceCollection AddMcpServices(this IServiceCollection services)
    {
        if (services is null) throw new ArgumentNullException(nameof(services));

        services.AddOptions<McpServerOptions>()
            .BindConfiguration(ConfigurationConstants.Section);

        services.TryAddSingleton<SchemaBuilder>();
        services.TryAddSingleton<DescriptorMapper>();
        services.TryAddSingleton<TimeProvider>(_ => TimeProvider.System);
        services.TryAddSingleton<McpEntityRegistry>();
        services.TryAddSingleton<Koan.Mcp.CustomTools.McpCustomToolRegistry>();
        services.TryAddSingleton<Koan.Mcp.CustomTools.McpCustomToolInvoker>();
        services.TryAddSingleton<Koan.Mcp.CustomTools.McpAiWorkRegistry>();
        services.TryAddSingleton<McpAiWorkExecutor>();
        services.TryAddSingleton<Koan.Mcp.CustomTools.RouteToolInvoker>();
        services.TryAddSingleton<Koan.Mcp.CustomTools.AddressReader>();
        services.AddHostedService<Koan.Mcp.CustomTools.McpToolStartCheck>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.AspNetCore.Routing.MatcherPolicy, Koan.Mcp.CustomTools.NamedActionPolicy>());
        services.TryAddSingleton<RequestTranslator>();
        services.TryAddSingleton<ResponseTranslator>();
        services.TryAddSingleton<EndpointToolExecutor>();
        services.TryAddSingleton<Koan.AI.IAiToolProvider, McpAiToolProvider>();
        services.TryAddSingleton<Koan.Mcp.Resources.McpSurfaceProjector>();
        services.TryAddSingleton<Koan.Mcp.Resources.AccessMapProjector>();
        services.TryAddSingleton<IMcpTransportDispatcher, StreamJsonRpcTransportDispatcher>();
        services.TryAddSingleton<McpServer>();
        services.AddHostedService<StdioTransport>();

        services.TryAddEnumerable(ServiceDescriptor.Singleton<Koan.Mcp.Resources.IMcpResourceProvider, Koan.Mcp.Resources.EntityCatalogResourceProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Koan.Mcp.Resources.IMcpResourceProvider, Koan.Mcp.Resources.SelfResourceProvider>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Koan.Mcp.Resources.IMcpResourceProvider, Koan.Mcp.Resources.RuntimeFactsResourceProvider>());

        services.TryAddSingleton<McpRpcDispatcher>();
        services.TryAddSingleton<StreamableHttpTransport>();
        services.TryAddSingleton<IMcpCapabilityReporter, McpCapabilityReporter>();

        services.AddCors();

        return services;
    }
}
