using System.Net;
using System.Text.Json;
using AwesomeAssertions;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Web.Auth.Integration.Tests.CustomProtocol;
using Koan.Web.Auth.Providers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Web.Auth.Integration.Tests;

/// <summary>
/// ARCH-0151: each provider is a node (<c>auth:{id}</c>) that no one requires. A provider configuration refuses, or
/// whose scheme no connector registers, leaves the host up and ready: its node says what to change, discovery does not
/// offer it, and its challenge answers <c>404</c> (refused) or <c>503</c> (not ready), never a server error.
/// </summary>
public sealed class ProviderNodeSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_provider_that_cannot_serve_degrades_its_node_and_never_stops_the_host()
    {
        await using var app = await DevAuthSpec.App.Start("Development", new()
        {
            // Explicit OIDC with no secret: refused by configuration.
            ["Koan:Web:Auth:Providers:corporate:Authority"] = "https://identity.example.test",
            ["Koan:Web:Auth:Providers:corporate:ClientId"] = "client",
            // A protocol this host knows, whose scheme no connector registers.
            ["Koan:Web:Auth:Providers:orphan:Type"] = "synthetic",
        }, services => services.AddSingleton<IAuthProtocol, ProbeAuthProtocol>());
        using var client = app.NewClient();
        var catalog = app.Services.GetRequiredService<IAuthProviderCatalog>();

        var corporate = catalog.Find("corporate")!;
        corporate.Eligible.Should().BeFalse();
        await corporate.Node.Recheck(Ct);
        corporate.Node.Id.Should().Be("auth:corporate");
        corporate.Status.State.Should().Be(NodeState.Unavailable);
        corporate.Status.Reason.Should().Be(AdapterReason.Misconfigured);
        corporate.Status.Correction.Should().Contain("Koan:Web:Auth:Providers:corporate:ClientSecret is missing");

        var orphan = catalog.Find("orphan")!;
        orphan.Eligible.Should().BeTrue();
        var notReady = async () => await orphan.Node.Ready(Ct);
        await notReady.Should().ThrowAsync<NodeNotReadyException>();
        orphan.Status.Reason.Should().Be(AdapterReason.NotInstalled);

        using (var refused = await client.GetAsync("/auth/corporate/challenge", Ct))
            refused.StatusCode.Should().Be(HttpStatusCode.NotFound);
        using (var unavailable = await client.GetAsync("/auth/orphan/challenge", Ct))
        {
            unavailable.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
            var body = await unavailable.Content.ReadAsStringAsync(Ct);
            body.Should().Contain("provider_unavailable").And.NotContain("Koan:Web:Auth");
        }

        using var discovery = await client.GetAsync("/.well-known/auth/providers", Ct);
        using var document = JsonDocument.Parse(await discovery.Content.ReadAsStringAsync(Ct));
        document.RootElement.EnumerateArray().Select(p => p.GetProperty("id").GetString())
            .Should().Contain("test").And.NotContain(["corporate", "orphan"]);

        using var ready = await client.GetAsync("/health/ready", Ct);
        ready.StatusCode.Should().Be(HttpStatusCode.OK, "no one requires a provider node");
    }
}
