using System;
using System.Threading;
using System.Threading.Tasks;
using Koan.Core;
using Koan.Core.Context;
using Koan.Core.Modules;
using Koan.Core.Provenance;
using Koan.Data.Abstractions;
using Koan.Core.Semantics;
using Koan.Core.Semantics.Contributions;
using Koan.Core.Scope;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Koan.Tenancy.Infrastructure;

namespace Koan.Tenancy.Initialization;

/// <summary>
/// Lights tenancy up when the <c>Koan.Tenancy</c> package is referenced (Reference = Intent, ARCH-0099 §1): binds
/// the posture options, resolves the runtime posture once (<see cref="TenancyRuntime"/>), registers durable tenant
/// context carriage through Core, and contributes one hard <c>tenant</c> scope dimension. Active pillars
/// compile their own physical realization; Tenancy does not register Data, Cache, or Storage mechanics. Not
/// referencing this module leaves the family plan empty (structural no-op). There is no <c>Off</c> state — the
/// posture (dev-open / prod-closed), not a flag, decides how an otherwise-missing tenant is resolved.
/// </summary>
[ProvidesCapability("koan.tenancy")]
public sealed class TenancyModule : KoanModule, IContributeTo<ScopeContributionTarget>
{
    private IsolationGrade _configuredGrade = IsolationGrade.Logical;

    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<TenancyOptions>(TenancyOptions.SectionPath);
        services.TryAddSingleton<TenancyRuntime>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IKoanContextCarrier, TenantContextCarrier>());
        services.Replace(ServiceDescriptor.Singleton<IMaintenanceScopes, TenantMaintenanceScopes>());
        _configuredGrade = ResolveConfiguredIsolationGrade(services);

        // Durable carriage is a separate Core concern. The scope contribution below declares tenant meaning
        // once; active pillars compile their own physical realization without Tenancy referencing them.
    }

    public void Contribute(ScopeContributionTarget target) => target.Require(
        Constants.Scope.TenantDimensionId,
        ReadScopeValue,
        static type => !TenantScopeMetadata.IsHostScopedType(type),
        Constants.Scope.Correction,
        grade: _configuredGrade);

    private static ScopeValue ReadScopeValue()
    {
        if (Tenant.Current is { IsHost: true }) return ScopeValue.Host;
        return TenancyAmbient.EffectiveTenantId() is { Length: > 0 } tenantId
            ? ScopeValue.For(tenantId)
            : ScopeValue.Missing;
    }

    private static IsolationGrade ResolveConfiguredIsolationGrade(IServiceCollection services)
    {
        var grade = IsolationGrade.Logical;
        var cfg = TryFindConfiguration(services);
        var raw = Koan.Core.Configuration.ReadFirst(
            cfg,
            new[]
            {
                $"{TenancyOptions.SectionPath}:{nameof(TenancyOptions.IsolationGrade)}",
                $"Tenancy:{nameof(TenancyOptions.IsolationGrade)}"
            });
        if (!string.IsNullOrWhiteSpace(raw)
            && Enum.TryParse<IsolationGrade>(raw, ignoreCase: true, out var parsed)
            && Enum.IsDefined(parsed))
        {
            grade = parsed;
        }

        foreach (var descriptor in services)
        {
            if (descriptor.ImplementationInstance is ConfigureNamedOptions<TenancyOptions> configure
                && string.Equals(configure.Name, Microsoft.Extensions.Options.Options.DefaultName, StringComparison.Ordinal)
                && configure.Action is not null)
            {
                var probe = new TenancyOptions { IsolationGrade = grade };
                configure.Action(probe);
                grade = probe.IsolationGrade;
            }
        }

        return grade;
    }

    private static IConfiguration? TryFindConfiguration(IServiceCollection services)
    {
        for (var i = services.Count - 1; i >= 0; i--)
        {
            var descriptor = services[i];
            if (descriptor.ServiceType != typeof(IConfiguration)) continue;
            if (descriptor.ImplementationInstance is IConfiguration cfg) return cfg;
            if (descriptor.ImplementationFactory is { } factory)
            {
                try
                {
                    if (factory(new InstanceLookupProvider(services)) is IConfiguration built)
                        return built;
                }
                catch
                {
                    // Fall through to HostBuilderContext / env lookup.
                }
            }
        }

        for (var i = services.Count - 1; i >= 0; i--)
        {
            if (services[i].ServiceType == typeof(HostBuilderContext)
                && services[i].ImplementationInstance is HostBuilderContext context
                && context.Configuration is not null)
            {
                return context.Configuration;
            }
        }

        return null;
    }

    private sealed class InstanceLookupProvider(IServiceCollection services) : IServiceProvider
    {
        public object? GetService(Type serviceType)
        {
            for (var i = services.Count - 1; i >= 0; i--)
            {
                var descriptor = services[i];
                if (descriptor.ServiceType == serviceType && descriptor.ImplementationInstance is not null)
                    return descriptor.ImplementationInstance;
            }

            return null;
        }
    }

    public override Task Start(IServiceProvider services, CancellationToken ct)
    {
        var env = services.GetRequiredService<IHostEnvironment>();
        var runtime = services.GetRequiredService<TenancyRuntime>();
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger("Koan.Tenancy");

        if (runtime.Posture == TenancyPosture.Open && !KoanEnv.Gate.DevelopmentOnly(env))
            throw new InvalidOperationException(
                "Tenancy posture resolved to Open outside Development. Remove the " +
                $"{TenancyOptions.SectionPath}:Posture=Open override or run the host in Development.");

        if (runtime.Posture == TenancyPosture.Open)
            logger?.LogInformation(
                "Tenancy posture resolved: Open; unscoped operations use local tenant '{TenantId}'.",
                Constants.Development.TenantId);
        else
            logger?.LogInformation("Tenancy posture resolved: Closed; unscoped tenant operations fail closed.");

        return Task.CompletedTask;
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env)
    {
        module.Describe(Version);

        var overrideRaw = cfg[$"{TenancyOptions.SectionPath}:Posture"];
        TenancyPosture? overridePosture =
            Enum.TryParse<TenancyPosture>(overrideRaw, ignoreCase: true, out var parsed) ? parsed : null;
        var posture = TenancyPostureResolver.Resolve(KoanEnv.Gate.DevelopmentOnly(env), overridePosture);

        var source = overridePosture is null ? (KoanEnv.Gate.DevelopmentOnly(env) ? "dev-open" : "closed") : "override";
        module.SetSetting("Tenancy", b => b.Value(
            $"posture={posture} ({source}); segmentation=tenant/hard; realization=pillar-owned"));
    }
}
