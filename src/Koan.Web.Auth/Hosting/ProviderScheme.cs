using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Web.Auth.Providers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Web.Auth.Hosting;

/// <summary>
/// A provider node's Validate-tier step (<c>auth.scheme</c>): the verdict configuration gave the provider when the plan
/// refused it, and otherwise the provider's ASP.NET scheme, seeded for the OIDC and OAuth2 protocols with the node's
/// credential (<see cref="AuthSchemeSeeder"/>) or registered by the provider's connector. A failure is the node's
/// verdict, never a thrown host start.
/// </summary>
internal sealed class ProviderScheme(AuthProviderRoute route, IServiceProvider services) : IInitializationStep
{
    public InitializationTier Tier => InitializationTier.Validate;
    public int Order => 0;
    public string Id => "auth.scheme";

    public async ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct)
    {
        if (route.Refusal is { } refusal) return refusal;

        var schemes = services.GetRequiredService<IAuthenticationSchemeProvider>();
        try
        {
            if (await schemes.GetSchemeAsync(route.Id) is null)
                AuthSchemeSeeder.Seed(route, node.Credential?.Reveal(), services);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return StepVerdict.CouldNot(AdapterReason.Misconfigured,
                $"The '{route.Info.Protocol}' scheme of provider '{route.Id}' could not be built: {error.Message}",
                $"Correct Koan:Web:Auth:Providers:{route.Id}, or disable or remove the provider.",
                untilChanged: true);
        }

        if (await schemes.GetSchemeAsync(route.Id) is not null) return StepVerdict.Fine;
        return StepVerdict.CouldNot(AdapterReason.NotInstalled,
            $"Provider '{route.Id}' speaks '{route.Info.Protocol}', but no authentication scheme '{route.Id}' is registered.",
            $"Reference the connector that registers scheme '{route.Id}', or disable or remove the provider.");
    }
}
