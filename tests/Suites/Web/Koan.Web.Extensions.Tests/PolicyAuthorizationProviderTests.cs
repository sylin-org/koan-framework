using System;
using System.Collections.Generic;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.AspNetCore.Authorization;
using Koan.Web.Authorization;
using Koan.Web.Extensions.Authorization;
using Koan.Web.Extensions.Capabilities;
using Koan.Web.Hooks;
using Xunit;

namespace Koan.Web.Extensions.Tests;

/// <summary>
/// SEC-0002 step 3 — the seam (RBAC floor + PolicyAuthorizationProvider) resolves a capability action through
/// Entity → Defaults → DefaultBehavior, and a non-capability action correctly defers to the seam's general default
/// instead of the capability DefaultBehavior.
/// </summary>
public sealed class PolicyAuthorizationProviderTests
{
    private sealed class Widget { }

    private sealed class FakeAuthz : IAuthorizationService
    {
        private readonly Func<string, bool> _ok;
        public FakeAuthz(Func<string, bool> ok) => _ok = ok;
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, IEnumerable<IAuthorizationRequirement> requirements)
            => Task.FromResult(AuthorizationResult.Failed());
        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName)
            => Task.FromResult(_ok(policyName) ? AuthorizationResult.Success() : AuthorizationResult.Failed());
    }

    private static readonly ClaimsPrincipal User = new(new ClaimsIdentity("test"));
    private const string Action = CapabilityActions.Audit.Snapshot;

    private static IAuthorize Seam(CapabilityAuthorizationOptions caps, Func<string, bool>? authz = null)
    {
        var providers = new IAuthorizationProvider[]
        {
            new RbacAuthorizationProvider(),
            new PolicyAuthorizationProvider(caps, new FakeAuthz(authz ?? (_ => false))),
        };
        return new Authorizer(providers, Microsoft.Extensions.Options.Options.Create(new AuthorizeOptions()));
    }

    private static async Task<bool> Allowed(IAuthorize seam, string action)
        => (await seam.Authorize(new AuthorizeRequest { Subject = User, Action = action, Resource = typeof(Widget) })) is AuthorizeDecision.Allow;

    [Fact]
    public async Task Unmapped_action_allowed_when_the_application_chose_to_allow()
        => (await Allowed(Seam(new CapabilityAuthorizationOptions { DefaultBehavior = CapabilityDefaultBehavior.Allow }), Action)).Should().BeTrue();

    [Fact]
    public async Task Unmapped_action_denied_by_default()
        => (await Allowed(Seam(new CapabilityAuthorizationOptions()), Action)).Should().BeFalse();

    [Fact]
    public async Task Mapped_default_policy_is_evaluated()
    {
        var caps = new CapabilityAuthorizationOptions();
        caps.Defaults.Audit.Snapshot = "can-snapshot";
        (await Allowed(Seam(caps, p => p == "can-snapshot"), Action)).Should().BeTrue();
        (await Allowed(Seam(caps, _ => false), Action)).Should().BeFalse();
    }

    [Fact]
    public async Task Entity_mapping_overrides_defaults()
    {
        var caps = new CapabilityAuthorizationOptions();
        caps.Defaults.Audit.Snapshot = "default-policy";
        caps.Entities[typeof(Widget).FullName!] = new CapabilityPolicy();
        caps.Entities[typeof(Widget).FullName!].Audit.Snapshot = "widget-policy";
        (await Allowed(Seam(caps, p => p == "widget-policy"), Action)).Should().BeTrue();
    }

    [Fact]
    public async Task Empty_entity_mapping_falls_back_to_defaults()
    {
        var caps = new CapabilityAuthorizationOptions();
        caps.Defaults.Audit.Snapshot = "default-policy";
        caps.Entities[typeof(Widget).FullName!] = new CapabilityPolicy();
        (await Allowed(Seam(caps, p => p == "default-policy"), Action)).Should().BeTrue();
    }

    [Fact]
    public async Task Non_capability_action_uses_seam_default_not_capability_DefaultBehavior()
        // capability DefaultBehavior.Deny must NOT govern a non-capability action — the provider defers and
        // the seam's general default (Allow) applies.
        => (await Allowed(Seam(new CapabilityAuthorizationOptions { DefaultBehavior = CapabilityDefaultBehavior.Deny }), "not.a.capability.action"))
            .Should().BeTrue();

    [Fact]
    public async Task Allow_default_does_not_admit_an_anonymous_caller()
    {
        var seam = Seam(new CapabilityAuthorizationOptions { DefaultBehavior = CapabilityDefaultBehavior.Allow });
        var anonymous = new ClaimsPrincipal(new ClaimsIdentity());
        (await seam.Authorize(new AuthorizeRequest { Subject = anonymous, Action = Action, Resource = typeof(Widget) }))
            .Should().NotBeOfType<AuthorizeDecision.Allow>();
    }

    [Fact]
    public async Task Entity_mapping_is_keyed_by_full_name_not_short_name()
    {
        var caps = new CapabilityAuthorizationOptions();
        caps.Entities["Widget"] = new CapabilityPolicy();
        caps.Entities["Widget"].Audit.Snapshot = "short-name-policy";
        (await Allowed(Seam(caps, p => p == "short-name-policy"), Action)).Should().BeFalse();
    }
}
