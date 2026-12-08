using Koan.Testing.Integration;
using Koan.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Koan.Identity.Erasure;
using Koan.Identity.Roles;
using Xunit;

namespace Koan.Identity.Tests;

public sealed class IdentityHostFixture : IAsyncLifetime, IKoanHostFixture
{
    private IntegrationHost? _host;
    public IServiceProvider Services => _host?.Services ?? throw new InvalidOperationException("Host not started.");
    IServiceProvider? IKoanHostFixture.Services => _host?.Services;
    public async ValueTask InitializeAsync() => _host = await Boot();

    /// <summary>
    /// Boots the identity host shape. <paramref name="declare"/> runs while the host composes, the only window in which
    /// a role lifecycle handler is accepted, so a spec that needs handlers boots a host of its own that declares them.
    /// </summary>
    public static Task<IntegrationHost> Boot(Action? declare = null)
        => KoanIntegrationHost.Configure().ConfigureServices(services =>
        {
            services.TryAddEnumerable(ServiceDescriptor.Scoped<IIdentityErasureContributor, TestIdentityErasureContributor>());
            if (declare is null) services.AddKoan(); else services.AddKoan(declare);
        }).Start();
    public async ValueTask DisposeAsync() { if (_host is not null) await _host.DisposeAsync(); }
}

internal sealed class IdentityRoleTestClient(RoleCollection roles)
{
    public async Task<RoleMember> Grant(string person, string key)
    {
        if (await roles.Get(key) is null) await roles.Define(key, key, ["global:test"]);
        return await roles.Add(key, person);
    }
    public Task<bool> Revoke(string person, string key) => roles.Remove(key, person);
    public async Task<IReadOnlyList<TestRoleGrant>> List(string person)
        => (await roles.ForPerson(person)).Select(role => new TestRoleGrant(role.Key)).ToArray();
}
internal sealed record TestRoleGrant(string RoleKey);
