using Koan.Core.Nodes;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Koan.Web.Auth.Options;
using Koan.Web.Auth.Providers;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Koan.Web.Auth.Tests;

/// <summary>
/// A provider plan over a graph of its own, with the services its nodes' steps read; the server has bound an address
/// unless the test registers its own <see cref="IServer"/>.
/// </summary>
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
        services.TryAddSingleton<IServer>(new BoundServer("http://127.0.0.1:5080"));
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

    /// <summary>Runs provider <paramref name="id"/>'s node and requires it to serve, naming what it said if not.</summary>
    public static async Task Serves(this AuthProviderPlan plan, string id)
    {
        var status = await plan.Run(id);
        Assert.True(status.Serves, $"auth:{id} is {status.State} ({status.Reason}): {status.Message} {status.Correction}");
    }

    /// <summary>Runs provider <paramref name="id"/>'s node and returns its status.</summary>
    public static async Task<NodeStatus> Run(this AuthProviderPlan plan, string id)
    {
        var node = plan.Find(id)!.Node;
        await node.Recheck(TestContext.Current.CancellationToken);
        return node.Status;
    }
}

/// <summary>A server that has bound <c>addresses</c>; one can be bound later with <see cref="Bind"/>.</summary>
internal sealed class BoundServer : IServer
{
    private readonly ServerAddressesFeature _addresses = new();

    public BoundServer(params string[] addresses)
    {
        foreach (var address in addresses) _addresses.Addresses.Add(address);
        Features.Set<IServerAddressesFeature>(_addresses);
    }

    public IFeatureCollection Features { get; } = new FeatureCollection();

    public void Bind(string address) => _addresses.Addresses.Add(address);

    public Task StartAsync<TContext>(Microsoft.AspNetCore.Hosting.Server.IHttpApplication<TContext> application, CancellationToken cancellationToken)
        where TContext : notnull => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public void Dispose() { }
}
