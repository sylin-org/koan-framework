using Koan.Core.Nodes;
using Koan.Web.Auth.Options;
using Koan.Web.Auth.Providers;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Web.Auth.Tests;

/// <summary>A provider plan over a graph of its own, with the services its nodes' steps read.</summary>
internal static class PlanHost
{
    public static ServiceProvider Build(
        AuthOptions options,
        IEnumerable<AuthProviderDefinition> definitions,
        IEnumerable<IAuthProtocol>? protocols = null,
        Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddAuthentication();
        configure?.Invoke(services);
        var graph = new AdapterGraph(TimeProvider.System);
        var listed = definitions.ToArray();
        services.AddSingleton(sp => new AuthProviderPlan(
            Microsoft.Extensions.Options.Options.Create(options), listed, protocols ?? [], graph, sp));
        return services.BuildServiceProvider();
    }

    /// <summary>A plan whose nodes are never run: the steps would find no services.</summary>
    public static AuthProviderPlan Compile(
        AuthOptions options,
        IEnumerable<AuthProviderDefinition> definitions,
        IEnumerable<IAuthProtocol>? protocols = null)
        => new(Microsoft.Extensions.Options.Options.Create(options), definitions, protocols ?? [],
            new AdapterGraph(TimeProvider.System), new ServiceCollection().BuildServiceProvider());

    /// <summary>Runs provider <paramref name="id"/>'s node and returns its status.</summary>
    public static async Task<NodeStatus> Run(this AuthProviderPlan plan, string id)
    {
        var node = plan.Find(id)!.Node;
        await node.Recheck(TestContext.Current.CancellationToken);
        return node.Status;
    }
}
