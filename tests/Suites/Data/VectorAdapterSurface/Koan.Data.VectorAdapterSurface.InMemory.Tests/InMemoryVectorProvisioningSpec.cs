using Koan.Core;
using Koan.Core.Diagnostics;
using Koan.Core.Hosting.App;
using Koan.Core.Nodes;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Naming;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Tenancy;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.InMemory.Tests;

public sealed class InMemoryVectorProvisioningSpec
{
    public sealed class ProvDoc : Entity { }

    [Fact]
    public async Task InMemory_missing_space_is_created_in_Development_and_records_native_visibility_fact()
    {
        await using var host = await KoanIntegrationHost.Configure()
            .WithEnvironment(Environments.Development)
            .WithSetting("Koan:Providers:Vector", "inmemory")
            .ConfigureServices(services => services.AddKoan(koan =>
                koan.Data.Source("Default").Vector<ProvDoc>(v => v.Name("prov").Dimensions(2))))
            .Start(TestContext.Current.CancellationToken);

        using var scope = AppHost.PushScope(host.Services);
        using var tenant = Tenant.Use("prov");
        await Vector<ProvDoc>.Save("a", [1f, 0f]);
        Assert.NotNull(await Vector<ProvDoc>.Get("a"));

        var factsJson = KoanFactJson.Serialize(host.Services.GetRequiredService<IKoanRuntimeFacts>().Current);
        Assert.Contains("visibility=native", factsJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InMemory_missing_space_is_refused_in_Production_without_consent_and_allowed_with_AllowMagicInProduction()
    {
        await using (var host = await KoanIntegrationHost.Configure()
            .WithEnvironment(Environments.Production)
            .WithSetting("Koan:Providers:Vector", "inmemory")
            .ConfigureServices(services => services.AddKoan(koan =>
                koan.Data.Source("Default").Vector<ProvDoc>(v => v.Name("prov").Dimensions(2))))
            .Start(TestContext.Current.CancellationToken))
        {
            using var scope = AppHost.PushScope(host.Services);
            using var tenant = Tenant.Use("prov");
            var error = await Assert.ThrowsAsync<NodeNotReadyException>(() => Vector<ProvDoc>.Save("a", [1f, 0f]));
            Assert.Contains(ProvisioningGate.Refusal, error.Message, StringComparison.Ordinal);
        }

        await using (var host = await KoanIntegrationHost.Configure()
            .WithEnvironment(Environments.Production)
            .WithSetting("Koan:AllowMagicInProduction", "true")
            .WithSetting("Koan:Providers:Vector", "inmemory")
            .ConfigureServices(services => services.AddKoan(koan =>
                koan.Data.Source("Default").Vector<ProvDoc>(v => v.Name("prov").Dimensions(2))))
            .Start(TestContext.Current.CancellationToken))
        {
            using var scope = AppHost.PushScope(host.Services);
            using var tenant = Tenant.Use("prov");
            await Vector<ProvDoc>.Save("a", [1f, 0f]);
            Assert.NotNull(await Vector<ProvDoc>.Get("a"));
        }
    }

    [Fact]
    public async Task InMemory_already_present_space_serves_in_Production_without_consent()
    {
        await using var host = await KoanIntegrationHost.Configure()
            .WithEnvironment(Environments.Production)
            .WithSetting("Koan:Providers:Vector", "inmemory")
            .ConfigureServices(services => services.AddKoan(koan =>
                koan.Data.Source("Default").Vector<ProvDoc>(v => v.Name("prov").Dimensions(2))))
            .Start(TestContext.Current.CancellationToken);

        var factory = (IVectorStoreFactory)host.Services.GetRequiredService<IEnumerable<IVectorAdapterFactory>>()
            .Single(static f => string.Equals(f.Provider, "inmemory", StringComparison.OrdinalIgnoreCase));
        var plan = new VectorSpacePlan("Default", "prov", 2, VectorMetric.Cosine, VectorVisibility.Session);
        var container = StorageNameGenerator.Compose(
            typeof(ProvDoc),
            null,
            factory.GetNamingCapability(host.Services),
            ((INamingProvider)factory).Names,
            "Default",
            host.Services);
        var shape = (IVectorSpaceShape)factory.CreateStore<ProvDoc, string>(host.Services, null!, plan);
        await shape.Create(new VectorSpace(container, plan, string.Empty), TestContext.Current.CancellationToken);

        using var scope = AppHost.PushScope(host.Services);
        using var tenant = Tenant.Use("prov");
        await Vector<ProvDoc>.Save("a", [1f, 0f]);
        Assert.NotNull(await Vector<ProvDoc>.Get("a"));
    }
}
