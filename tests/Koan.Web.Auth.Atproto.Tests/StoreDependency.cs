using System.Net;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core.Decorators;
using Koan.Data.Core.Stores;
using Koan.Web.Auth.Providers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Web.Auth.Atproto.Tests;

/// <summary>
/// Auth A9: the AT Protocol provider node depends on its data store's conditional-write capability.
/// A store without conditional replacement leaves <c>auth:atproto</c> unavailable with
/// <see cref="AdapterReason.MissingDependency"/> and a correction, while the host still starts
/// and readiness stays healthy.
/// </summary>
public sealed class StoreDependency
{
    [Fact]
    public async Task A_host_on_a_store_without_conditional_replace_starts_with_atproto_unavailable_and_readiness_healthy()
    {
        var folder = Path.Combine(Path.GetTempPath(), "koan-atproto-dep-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var settings = new Dictionary<string, string?>
        {
            ["Koan:Environment"] = "Development",
            ["Koan:BackgroundServices:Enabled"] = "false",
            ["Logging:LogLevel:Default"] = "Warning",
            ["Koan:Web:Auth:Providers:atproto:Scopes:0"] = "atproto",
            ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
            ["Koan:Data:Sources:Default:ConnectionString"] = $"Data Source={Path.Combine(folder, "store.sqlite")};Pooling=False",
        };

        var host = Host.CreateDefaultBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.UseEnvironment("Development");
                web.UseContentRoot(AppContext.BaseDirectory);
                web.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(settings));
                web.ConfigureServices(services =>
                {
                    services.AddKoan();
                    services.AddSingleton<IStorePathDecorator>(new NoConditionalReplaceDecorator());
                });
                web.Configure(_ => { });
            })
            .Build();

        try
        {
            // Must start cleanly rather than throwing in AtprotoAuthModule.Start.
            await host.StartAsync(TestContext.Current.CancellationToken);

            var provider = host.Services.GetRequiredService<IAuthProviderCatalog>().Find("atproto");
            Assert.NotNull(provider);
            Assert.Contains(
                provider.Node.Declaration.Dependencies,
                static dependency => dependency.Capability == typeof(IDataDefaultSource));

            await provider.Node.Recheck(TestContext.Current.CancellationToken);

            Assert.Equal(NodeState.Unavailable, provider.Node.Status.State);
            Assert.Equal(AdapterReason.MissingDependency, provider.Node.Status.Reason);
            Assert.Contains("conditional", provider.Node.Status.Message ?? "", StringComparison.OrdinalIgnoreCase);
            Assert.Contains("AtprotoSession", provider.Node.Status.Correction ?? "", StringComparison.Ordinal);

            // Readiness remains healthy because auth:atproto is not a required node.
            using var client = host.GetTestClient();
            using var response = await client.GetAsync("/health/ready", TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        finally
        {
            try { await host.StopAsync(CancellationToken.None); } catch { }
            host.Dispose();
            try { Directory.Delete(folder, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class NoConditionalReplaceDecorator : IStorePathDecorator
    {
        public IStorePath<TEntity, TKey>? TryDecorate<TEntity, TKey>(
            IStorePath<TEntity, TKey> path, DataRepositoryDecorationContext context, IServiceProvider services)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
            => new NoConditionalReplacePath<TEntity, TKey>(path);
    }

    private sealed class NoConditionalReplacePath<TEntity, TKey>(IStorePath<TEntity, TKey> inner)
        : DelegatingStorePath<TEntity, TKey>(inner)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        public override StorePathCapabilities<TEntity> Capabilities { get; } = inner.Capabilities with
        {
            Bound = inner.Capabilities.Bound with { ConditionalReplace = false }
        };
    }
}
