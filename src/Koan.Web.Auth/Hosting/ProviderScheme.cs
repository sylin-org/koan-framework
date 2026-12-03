using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Koan.Web.Auth.Providers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Web.Auth.Hosting;

/// <summary>
/// A provider node's Validate-tier step (<c>auth.scheme</c>): the verdict configuration gave the provider when the plan
/// refused it, and otherwise the provider's ASP.NET scheme, seeded for the OIDC and OAuth2 protocols with the node's
/// credential (<see cref="AuthSchemeSeeder"/>) or registered by the provider's connector. A failure is the node's
/// verdict, never a thrown host start. A scheme this step seeded is seeded again when the node's bound client is
/// another instance (its route or credential changed), so the scheme's back-channel is always the node's current client.
/// A self-hosted provider (served by this application) is ready once the host has bound an address its back-channel can
/// reach: until the host has started the step waits, and a host that started without one is unreachable, retried. A
/// connector protocol that declares <see cref="IAuthProtocolReadiness"/> is asked for its readiness first, and its
/// verdict is the node's.
/// </summary>
internal sealed class ProviderScheme(AuthProviderRoute route, IServiceProvider services, IAuthProtocolReadiness? readiness = null)
    : IInitializationStep
{
    public InitializationTier Tier => InitializationTier.Validate;
    public int Order => 0;
    public string Id => "auth.scheme";

    // The client the seeded scheme's back-channel came from; null while this step has seeded nothing.
    private AdapterHttp? _seededFrom;

    public async ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct)
    {
        if (route.Refusal is { } refusal) return refusal;
        if (route.Info.Protocol == AuthProviderProtocols.Oidc && AuthSchemeSeeder.IssuerRules(route.Id, services) is { Length: > 1 } rules)
        {
            return StepVerdict.CouldNot(AdapterReason.Misconfigured,
                $"Provider '{route.Id}' has {rules.Length} issuer rules ({string.Join(", ", rules.Select(rule => rule.GetType().Name))}); a provider takes one.",
                $"Reference one connector that sets an issuer rule for provider '{route.Id}'.",
                untilChanged: true);
        }

        if (readiness is not null && await readiness.Ready(route.Id, route.Options, services).ConfigureAwait(false) is { } verdict)
            return verdict;

        var schemes = services.GetRequiredService<IAuthenticationSchemeProvider>();
        try
        {
            if (_seededFrom is not null && !ReferenceEquals(_seededFrom, node.Http))
            {
                AuthSchemeSeeder.Forget(route.Id, services);
                _seededFrom = null;
            }

            if (await schemes.GetSchemeAsync(route.Id) is null)
            {
                AuthSchemeSeeder.Seed(route, node, services);
                if (await schemes.GetSchemeAsync(route.Id) is not null) _seededFrom = node.Http;
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return StepVerdict.CouldNot(AdapterReason.Misconfigured,
                $"The '{route.Info.Protocol}' scheme of provider '{route.Id}' could not be built: {error.Message}",
                $"Correct Koan:Web:Auth:Providers:{route.Id}, or disable or remove the provider.",
                untilChanged: true);
        }

        if (await schemes.GetSchemeAsync(route.Id) is not null)
        {
            if (!route.SelfHosted || await Bound(ct)) return StepVerdict.Fine;
            return StepVerdict.CouldNot(AdapterReason.Unreachable,
                $"Provider '{route.Id}' is served by this application, and the host has not bound an address yet.",
                "Bind the application with UseUrls, ASPNETCORE_URLS or ASPNETCORE_HTTP_PORTS.");
        }
        return StepVerdict.CouldNot(AdapterReason.NotInstalled,
            $"Provider '{route.Id}' speaks '{route.Info.Protocol}', but no authentication scheme '{route.Id}' is registered.",
            $"Reference the connector that registers scheme '{route.Id}', or disable or remove the provider.");
    }

    // True once the host has bound an address; while the host is still starting, waits for it to have started.
    private async Task<bool> Bound(CancellationToken ct)
    {
        if (SelfHostedBackchannelHandler.BoundBase(services) is not null) return true;
        if (services.GetService<IHostApplicationLifetime>() is { } lifetime && !lifetime.ApplicationStarted.IsCancellationRequested)
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using (lifetime.ApplicationStarted.Register(() => started.TrySetResult()))
                await started.Task.WaitAsync(ct).ConfigureAwait(false);
        }
        return SelfHostedBackchannelHandler.BoundBase(services) is not null;
    }
}
