using AwesomeAssertions;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Microsoft.Extensions.Options;
using Koan.Web.Auth.Options;
using Koan.Web.Auth.Providers;
using Xunit;

namespace Koan.Web.Auth.Tests;

public sealed class AuthProviderPlanTests
{
    [Fact]
    public void Unconfigured_connector_is_inactive_and_automatic_local_provider_wins()
    {
        var plan = Compile(
            new AuthOptions(),
            Oidc("google"),
            LocalOidc());

        plan.FindRoute("google")!.Refusal!.Reason.Should().Be(AdapterReason.NotConfigured);
        plan.Find("google")!.Eligible.Should().BeFalse();
        plan.Find("google")!.Node.Id.Should().Be("auth:google");
        plan.Default!.Id.Should().Be("test-oidc");
        plan.DefaultRoute!.ElectionReason.Should().Be("automatic-local-provider");
    }

    [Fact]
    public async Task Disabled_provider_is_an_inactive_node_with_reason_disabled()
    {
        var plan = Compile(
            new AuthOptions
            {
                Providers = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["google"] = new ProviderOptions { Enabled = false, ClientId = "client", ClientSecret = "secret" }
                }
            },
            Oidc("google"));

        plan.Find("google")!.Eligible.Should().BeFalse();
        var status = await plan.Run("google");
        status.State.Should().Be(NodeState.Inactive);
        status.Reason.Should().Be(AdapterReason.Disabled);
        status.Correction.Should().Contain("Koan:Web:Auth:Providers:google:Enabled=true");
    }

    [Fact]
    public void Explicit_complete_provider_wins_over_automatic_default()
    {
        var plan = Compile(
            new AuthOptions
            {
                Providers = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["google"] = new ProviderOptions
                    {
                        ClientId = "client",
                        ClientSecret = "secret"
                    }
                }
            },
            Oidc("google"),
            LocalOidc());

        plan.Default!.Id.Should().Be("google");
        plan.Default.Explicit.Should().BeTrue();
    }

    [Fact]
    public async Task Explicit_incomplete_provider_is_an_unavailable_node_with_exact_correction()
    {
        var plan = Compile(
            new AuthOptions
            {
                Providers = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["google"] = new ProviderOptions { ClientId = "client" }
                }
            },
            Oidc("google"));

        plan.Find("google")!.Eligible.Should().BeFalse();
        var status = await plan.Run("google");
        status.State.Should().Be(NodeState.Unavailable);
        status.Reason.Should().Be(AdapterReason.Misconfigured);
        status.Correction.Should().Contain("Koan:Web:Auth:Providers:google:ClientSecret is missing");
    }

    [Fact]
    public void Preferred_inactive_provider_fails_instead_of_silently_falling_back()
    {
        var act = () => Compile(
            new AuthOptions { PreferredProviderId = "google" },
            Oidc("google"),
            LocalOidc());

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*PreferredProviderId 'google'*not eligible*Configure Koan:Web:Auth:Providers:google*");
    }

    [Fact]
    public void Config_only_oidc_provider_is_a_first_class_candidate()
    {
        var plan = Compile(new AuthOptions
        {
            Providers = new(StringComparer.OrdinalIgnoreCase)
            {
                ["corporate"] = new ProviderOptions
                {
                    Type = AuthProviderProtocols.Oidc,
                    Authority = "https://identity.example.test",
                    ClientId = "client",
                    ClientSecret = "secret"
                }
            }
        });

        plan.Default!.Id.Should().Be("corporate");
        plan.Default.Explicit.Should().BeTrue();
        plan.Find("corporate")!.Protocol.Should().Be(AuthProviderProtocols.Oidc);
    }

    [Fact]
    public void Plans_are_host_owned_and_do_not_share_state()
    {
        var first = Compile(new AuthOptions(), LocalOidc());
        var second = Compile(new AuthOptions(), Oidc("google"));

        first.Default!.Id.Should().Be("test-oidc");
        second.Default.Should().BeNull();
        second.Find("test-oidc").Should().BeNull();
    }

    [Fact]
    public void Custom_protocol_validates_merged_options_once_and_joins_the_existing_plan()
    {
        ProviderOptions? observed = null;
        var calls = 0;
        var protocol = new TestProtocol("custom", (_, options) =>
        {
            calls++;
            observed = options;
            return [];
        });
        var plan = PlanHost.Compile(new AuthOptions
        {
            Providers = new(StringComparer.OrdinalIgnoreCase)
            {
                ["account"] = new ProviderOptions { Scopes = ["scoped"] }
            }
        }, [new AuthProviderDefinition("account", new ProviderOptions
        {
            Type = " CUSTOM ", DisplayName = "External account", ClientId = "baseline-client", Scopes = ["baseline"]
        })], [protocol]);

        calls.Should().Be(1);
        observed!.ClientId.Should().Be("baseline-client");
        observed.Scopes.Should().Equal("scoped");
        plan.Default!.Id.Should().Be("account");
        plan.Default.Protocol.Should().Be("custom");
        plan.Default.ChallengePath.Should().Be("/auth/account/challenge");
        plan.Default.Scopes.Should().Equal("scoped");
        plan.Find("account").Should().BeSameAs(plan.Default);
        calls.Should().Be(1, "reading the immutable plan must not re-run validation");
    }

    [Fact]
    public void Custom_protocol_correction_retains_its_own_configuration_path()
    {
        var protocol = new TestProtocol("custom", (_, _) => ["Set Koan:Web:Auth:Custom:KeyStore."]);
        var plan = PlanHost.Compile(new AuthOptions(),
            [new AuthProviderDefinition("account", new ProviderOptions { Type = "custom" }, Automatic: true)],
            [protocol]);

        var refusal = plan.FindRoute("account")!.Refusal!;
        refusal.Reason.Should().Be(AdapterReason.Misconfigured);
        $"{refusal.Message} {refusal.Correction}".Should().Match("*account*custom*Set Koan:Web:Auth:Custom:KeyStore.*");
    }

    [Fact]
    public void Explicit_unknown_protocol_is_refused_with_connector_correction()
    {
        var plan = Compile(new AuthOptions
        {
            Providers = new(StringComparer.OrdinalIgnoreCase)
            {
                ["account"] = new ProviderOptions { Type = "missing-protocol" }
            }
        });

        var refusal = plan.FindRoute("account")!.Refusal!;
        $"{refusal.Message} {refusal.Correction}".Should()
            .Match("*account*Type*supported:*oauth2*oidc*reference the connector*Koan:Web:Auth:Providers:account*");
    }

    [Fact]
    public void Inactive_custom_provider_does_not_validate_or_become_default()
    {
        var calls = 0;
        var protocol = new TestProtocol("custom", (_, _) => { calls++; return ["Must not run."]; });
        var plan = PlanHost.Compile(new AuthOptions(),
            [new AuthProviderDefinition("account", new ProviderOptions { Type = "custom" })], [protocol]);

        plan.FindRoute("account")!.Refusal!.Reason.Should().Be(AdapterReason.NotConfigured);
        plan.Default.Should().BeNull();
        calls.Should().Be(0);
    }

    [Fact]
    public void Duplicate_protocol_declarations_fail_instead_of_using_registration_order()
    {
        var act = () => PlanHost.Compile(new AuthOptions(), [],
            [new TestProtocol("custom", (_, _) => []), new TestProtocol(" CUSTOM ", (_, _) => [])]);

        act.Should().Throw<InvalidOperationException>().WithMessage("*declared more than once*");
    }

    [Theory]
    [InlineData(AuthProviderProtocols.Oidc)]
    [InlineData(AuthProviderProtocols.OAuth2)]
    public void Connector_cannot_replace_builtin_protocol_mechanics(string protocol)
    {
        var act = () => PlanHost.Compile(new AuthOptions(), [],
            [new TestProtocol(protocol, (_, _) => [])]);

        act.Should().Throw<InvalidOperationException>().WithMessage("*owned by Koan Web Auth*cannot be replaced*");
    }

    [Fact]
    public void Custom_protocol_availability_does_not_leak_between_hosts()
    {
        var definition = new AuthProviderDefinition("account", new ProviderOptions { Type = "custom" }, Automatic: true);
        var first = PlanHost.Compile(new AuthOptions(), [definition], [new TestProtocol("custom", (_, _) => [])]);
        var second = PlanHost.Compile(new AuthOptions(), [definition]);

        first.Default!.Id.Should().Be("account");
        second.Default.Should().BeNull();
        second.FindRoute("account")!.Refusal!.Correction.Should().Contain("reference the connector");
    }

    [Fact]
    public async Task A_protocol_that_declares_readiness_gives_its_providers_node_the_verdict_it_returns()
    {
        var protocol = new ReadyProtocol(StepVerdict.CouldNot(AdapterReason.Misconfigured, "No identity yet.", "Accept the application's URL."));
        var plan = PlanHost.Compile(new AuthOptions(),
            [new AuthProviderDefinition("account", new ProviderOptions { Type = "custom" }, Automatic: true)], [protocol]);

        var status = await plan.Run("account");

        status.State.Should().Be(NodeState.Unavailable);
        status.Reason.Should().Be(AdapterReason.Misconfigured);
        $"{status.Message} {status.Correction}".Should().Be("No identity yet. Accept the application's URL.");
        protocol.Asked.Should().Be("account");
    }

    [Fact]
    public void Provider_definition_dependencies_attach_to_the_node_when_eligible_and_omit_when_refused()
    {
        var dependency = NodeDependency.On("data:default");
        var eligible = new AuthProviderDefinition("account", new ProviderOptions { Type = "custom" }, Automatic: true, Dependencies: [dependency]);
        var refused = new AuthProviderDefinition("disabled-account", new ProviderOptions { Type = "custom", Enabled = false }, Automatic: true, Dependencies: [dependency]);

        var plan = PlanHost.Compile(new AuthOptions(), [eligible, refused], [new TestProtocol("custom", (_, _) => [])]);

        plan.Find("account")!.Node.Declaration.Dependencies.Should().ContainSingle().Which.Should().Be(dependency);
        plan.Find("disabled-account")!.Node.Declaration.Dependencies.Should().BeEmpty();
    }

    private class TestProtocol(string protocol, Func<string, ProviderOptions, IReadOnlyList<string>> validate) : IAuthProtocol
    {
        public string Protocol => protocol;
        public IReadOnlyList<string> Validate(string providerId, ProviderOptions options) => validate(providerId, options);
    }

    private sealed class ReadyProtocol(StepVerdict? verdict) : TestProtocol("custom", (_, _) => []), IAuthProtocolReadiness
    {
        public string? Asked { get; private set; }

        public ValueTask<StepVerdict?> Ready(string providerId, ProviderOptions options, IServiceProvider services)
        {
            Asked = providerId;
            return ValueTask.FromResult(verdict);
        }
    }

    private static AuthProviderPlan Compile(AuthOptions options, params AuthProviderDefinition[] definitions)
        => PlanHost.Compile(options, definitions);

    private static AuthProviderDefinition Oidc(string id)
        => AuthProviderDefinition.Oidc(
            id,
            id,
            $"/icons/{id}.svg",
            $"https://{id}.example.test",
            ["openid", "profile"],
            priority: 200);

    private static AuthProviderDefinition LocalOidc()
        => new(
            "test-oidc",
            new ProviderOptions
            {
                Type = AuthProviderProtocols.Oidc,
                DisplayName = "Test OIDC",
                Authority = "/.testoauth",
                ClientId = "test-client",
                ClientSecret = "test-secret",
                Scopes = ["openid"],
                Priority = 1
            },
            Automatic: true);
}
