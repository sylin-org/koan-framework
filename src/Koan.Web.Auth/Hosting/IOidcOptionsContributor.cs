using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Koan.Web.Auth.Options;

namespace Koan.Web.Auth.Hosting;

/// <summary>
/// Allows a connector module to customize maintained <see cref="OpenIdConnectOptions"/> for a specific
/// provider before <see cref="OpenIdConnectPostConfigureOptions"/> runs during scheme seeding.
/// </summary>
public interface IOidcOptionsContributor
{
    string ProviderId { get; }
    void Configure(OpenIdConnectOptions options, ProviderOptions config);
}
