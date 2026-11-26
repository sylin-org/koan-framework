using Koan.Core;
using Koan.Core.Composition;
using Koan.Core.Hosting.Registry;
using Koan.Core.Semantics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Core.Unit.Specs.Composition;

public sealed class ConfiguredEntitySpec
{
    public sealed record ConfiguredEntityInvocation(Type EntityType, IServiceCollection ScopedServices);

    public sealed class PublicConfiguredEntity : IConfiguredEntity
    {
        public static void Configure()
        {
            if (KoanCompositionScope.TryGetServices(out var services))
            {
                services.AddSingleton(new ConfiguredEntityInvocation(typeof(PublicConfiguredEntity), services));
            }
        }
    }

    public sealed class ExplicitConfiguredEntity : IConfiguredEntity
    {
        static void IConfiguredEntity.Configure()
        {
            if (KoanCompositionScope.TryGetServices(out var services))
            {
                services.AddSingleton(new ConfiguredEntityInvocation(typeof(ExplicitConfiguredEntity), services));
            }
        }
    }

    public sealed record ConfiguredRecord : IConfiguredEntity
    {
        public static void Configure()
        {
            if (KoanCompositionScope.TryGetServices(out var services))
            {
                services.AddSingleton(new ConfiguredEntityInvocation(typeof(ConfiguredRecord), services));
            }
        }
    }

    private sealed class PrivateConfiguredEntity : IConfiguredEntity
    {
        static void IConfiguredEntity.Configure()
        {
            if (KoanCompositionScope.TryGetServices(out var services))
            {
                services.AddSingleton(new ConfiguredEntityInvocation(typeof(PrivateConfiguredEntity), services));
            }
        }
    }

    public abstract class InactiveTestModule : KoanModule;

    public sealed class ActiveTestModule : KoanModule;

    [Fact]
    public void Configured_entities_run_once_per_host_inside_KoanCompositionScope_before_host_configure_callback()
    {
        var services = CreateBaseServices();
        var sawConfiguredEntitiesInsideCallback = false;

        services.AddKoan(() =>
        {
            var invocations = GetInvocations(services);
            sawConfiguredEntitiesInsideCallback =
                invocations.Any(i => i.EntityType == typeof(PublicConfiguredEntity))
                && invocations.Any(i => i.EntityType == typeof(ExplicitConfiguredEntity))
                && invocations.Any(i => i.EntityType == typeof(ConfiguredRecord))
                && invocations.Any(i => i.EntityType == typeof(PrivateConfiguredEntity));

            // Nested AddKoan() before freeze must not re-invoke entity configuration.
            services.AddKoan();
        });

        // Subsequent parameterless AddKoan() after freeze must also remain a no-op.
        services.AddKoan();

        sawConfiguredEntitiesInsideCallback.Should().BeTrue(
            "IConfiguredEntity.Configure() must run after module initialization and before the AddKoan() user callback");

        var finalInvocations = GetInvocations(services);
        finalInvocations.Should().ContainSingle(i => i.EntityType == typeof(PublicConfiguredEntity) && ReferenceEquals(i.ScopedServices, services));
        finalInvocations.Should().ContainSingle(i => i.EntityType == typeof(ExplicitConfiguredEntity) && ReferenceEquals(i.ScopedServices, services));
        finalInvocations.Should().ContainSingle(i => i.EntityType == typeof(ConfiguredRecord) && ReferenceEquals(i.ScopedServices, services));
        finalInvocations.Should().ContainSingle(i => i.EntityType == typeof(PrivateConfiguredEntity) && ReferenceEquals(i.ScopedServices, services));
    }

    [Fact]
    public void Independent_hosts_configure_entities_against_their_own_composition_scope_without_leaking_state()
    {
        var hostA = CreateBaseServices();
        var hostB = CreateBaseServices();

        hostA.AddKoan();
        hostB.AddKoan();

        var hostAInvocations = GetInvocations(hostA);
        var hostBInvocations = GetInvocations(hostB);

        hostAInvocations.Should().ContainSingle(i => i.EntityType == typeof(PublicConfiguredEntity) && ReferenceEquals(i.ScopedServices, hostA));
        hostAInvocations.Should().ContainSingle(i => i.EntityType == typeof(ExplicitConfiguredEntity) && ReferenceEquals(i.ScopedServices, hostA));
        hostAInvocations.Should().NotContain(i => ReferenceEquals(i.ScopedServices, hostB));

        hostBInvocations.Should().ContainSingle(i => i.EntityType == typeof(PublicConfiguredEntity) && ReferenceEquals(i.ScopedServices, hostB));
        hostBInvocations.Should().ContainSingle(i => i.EntityType == typeof(ExplicitConfiguredEntity) && ReferenceEquals(i.ScopedServices, hostB));
        hostBInvocations.Should().NotContain(i => ReferenceEquals(i.ScopedServices, hostA));
    }

    [Fact]
    public void GetEntityConfigurations_respects_constitution_module_activation()
    {
        var services = CreateBaseServices();
        services.AddKoan();

        var inactiveServices = ComposeWithConstitution(
            active: [],
            inactive: [InactiveDescriptor<InactiveTestModule>("Sylin.Koan.Spec.ConfiguredEntity.Inactive")],
            degraded: false);

        KoanRegistry.GetEntityConfigurations(inactiveServices)
            .Select(static pair => pair.Key)
            .Should().NotContain(typeof(PublicConfiguredEntity));

        var degradedServices = ComposeWithConstitution(
            active: [],
            inactive: [InactiveDescriptor<InactiveTestModule>("Sylin.Koan.Spec.ConfiguredEntity.Inactive")],
            degraded: true);

        KoanRegistry.GetEntityConfigurations(degradedServices)
            .Select(static pair => pair.Key)
            .Should().Contain(typeof(PublicConfiguredEntity));

        var activeServices = ComposeWithConstitution(
            active: [Descriptor<ActiveTestModule>("Sylin.Koan.Spec.ConfiguredEntity.Active")],
            inactive: [InactiveDescriptor<InactiveTestModule>("Sylin.Koan.Spec.ConfiguredEntity.Inactive")],
            degraded: false);

        KoanRegistry.GetEntityConfigurations(activeServices)
            .Select(static pair => pair.Key)
            .Should().Contain(typeof(PublicConfiguredEntity));
    }

    private static ServiceCollection CreateBaseServices()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        return services;
    }

    private static List<ConfiguredEntityInvocation> GetInvocations(IServiceCollection services)
        => services
            .Where(static d => d.ServiceType == typeof(ConfiguredEntityInvocation))
            .Select(static d => d.ImplementationInstance)
            .OfType<ConfiguredEntityInvocation>()
            .ToList();

    private static ServiceCollection ComposeWithConstitution(
        SemanticComponentDescriptor[] active,
        SemanticComponentDescriptor[] inactive,
        bool degraded)
    {
        var services = new ServiceCollection();
        var constitution = new SemanticHostConstitution(active, inactive, [], [], degraded);
        using var reader = new StringReader("schema|1");
        SemanticCompositionSession.GetOrCreate(services).CompleteModuleInitialization(
            KoanApplicationReferenceManifest.Parse(reader),
            constitution,
            SemanticModuleRuntime.Create(constitution));
        return services;
    }

    private static SemanticComponentDescriptor Descriptor<TModule>(string id)
        where TModule : KoanModule, new()
        => new(id, typeof(TModule), static () => new TModule());

    private static SemanticComponentDescriptor InactiveDescriptor<TModule>(string id)
        where TModule : KoanModule
        => new(id, typeof(TModule), static () => throw new InvalidOperationException("Inactive module factory must not run."));
}
