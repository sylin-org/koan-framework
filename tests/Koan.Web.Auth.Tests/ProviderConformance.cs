using Koan.Testing;
using Koan.Testing.Integration;

namespace Koan.Web.Auth.Tests;

/// <summary>
/// The core layer's conformance class on a provider's node (<c>auth:{id}</c>), configured with a client id and the
/// fixture's credential as its client secret. A provider reaches its identity provider only at sign-in, so its node has
/// no probe and passes the probe specs; <c>SecretRedaction</c> holds the node to the secret it was handed.
/// </summary>
public abstract class ProviderConformance(string provider) : AdapterConformance
{
    protected override string Node => $"auth:{provider}";

    protected override void Configure(KoanIntegrationHost.Builder host, int port, string credential)
        => Settings(host.WithSetting($"Koan:Web:Auth:Providers:{provider}:ClientId", "conformance-client")
            .WithSetting($"Koan:Web:Auth:Providers:{provider}:ClientSecret", credential));

    /// <summary>What the provider needs beyond its client id and secret.</summary>
    protected virtual void Settings(KoanIntegrationHost.Builder host) { }
}

public sealed class GoogleConformance() : ProviderConformance("google");

public sealed class MicrosoftConformance() : ProviderConformance("microsoft");

public sealed class DiscordConformance() : ProviderConformance("discord");

/// <summary>The local simulator, which outside Development serves only when enabled (TestProviderGate).</summary>
public sealed class TestProviderConformance() : ProviderConformance("test")
{
    protected override void Settings(KoanIntegrationHost.Builder host)
        => host.WithSetting("Koan:Web:Auth:TestProvider:Enabled", "true");
}
