using System.Security.Claims;
using AwesomeAssertions;
using Koan.Core.Hosting.App;
using Koan.Core.Security;
using Koan.Testing.Integration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Testing.Tests;

[Collection(nameof(ConformanceHostOwnershipCollection))]
public sealed class KoanTestHostSpec
{
    private sealed record ProbeMarker(string Value);

    [Fact]
    public async Task StartAsync_boots_AddKoan_sets_AppHost_Current_and_cleans_up_on_DisposeAsync()
    {
        AppHost.Current.Should().BeNull();

        IServiceProvider? startedServices;
        await using (var host = await KoanTestHost.StartAsync(
            configureServices: s => s.AddSingleton(new ProbeMarker("configured")),
            configureHost: b => b.WithSetting("Koan:Testing:Probe", "ok")))
        {
            startedServices = host.Services;
            AppHost.Current.Should().BeSameAs(startedServices);
            host.GetRequiredService<ProbeMarker>().Value.Should().Be("configured");
            host.GetRequiredService<IConfiguration>()["Koan:Testing:Probe"].Should().Be("ok");
        }

        AppHost.Current.Should().BeNull();
    }

    [Fact]
    public async Task StartAsync_restores_outer_AppHost_scope_on_DisposeAsync()
    {
        using var outer = new ServiceCollection().BuildServiceProvider();
        using var outerScope = AppHost.PushScope(outer);

        AppHost.Current.Should().BeSameAs(outer);

        await using (var host = await KoanTestHost.StartAsync())
        {
            AppHost.Current.Should().BeSameAs(host.Services);
        }

        AppHost.Current.Should().BeSameAs(outer);
    }

    [Fact]
    public void CreatePrincipal_constructs_authenticated_principal_with_subject_roles_and_tenant()
    {
        var principal = KoanTestHost.CreatePrincipal("alice", roles: ["admin", "reader"], tenantId: "tenant-1");

        principal.Identity.Should().NotBeNull();
        principal.Identity!.IsAuthenticated.Should().BeTrue();
        principal.Identity.AuthenticationType.Should().Be("Test");
        AuthSubject.AuthenticatedId(principal).Should().Be("alice");
        principal.FindFirst(AuthSubject.SubClaim)?.Value.Should().Be("alice");
        principal.FindFirst(ClaimTypes.NameIdentifier)?.Value.Should().Be("alice");
        principal.FindAll(ClaimTypes.Role).Select(c => c.Value).Should().BeEquivalentTo(["admin", "reader"]);
        principal.FindFirst("tenant_id")?.Value.Should().Be("tenant-1");
        principal.FindFirst("tid")?.Value.Should().Be("tenant-1");
    }
}
