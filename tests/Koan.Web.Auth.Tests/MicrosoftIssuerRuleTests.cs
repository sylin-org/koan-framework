using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using AwesomeAssertions;
using Koan.Web.Auth.Connector.Microsoft.Hosting;
using Koan.Web.Auth.Connector.Microsoft.Initialization;
using Koan.Web.Auth.Hosting;
using Koan.Web.Auth.Options;
using Koan.Web.Auth.Providers;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Koan.Web.Auth.Tests;

public sealed class MicrosoftIssuerRuleTests
{
    private static readonly Guid OrgTenantA = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid OrgTenantB = new("22222222-2222-2222-2222-222222222222");
    private static readonly Guid ConsumersTenant = MicrosoftIssuerRule.ConsumersTenantId;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Common_accepts_org_and_msa_tenants_when_iss_matches_tid(bool useJsonWebToken)
    {
        var validator = BuildValidator("https://login.microsoftonline.com/common/v2.0");

        foreach (var tid in new[] { OrgTenantA, ConsumersTenant })
        {
            var iss = $"https://login.microsoftonline.com/{tid:D}/v2.0";
            var token = CreateToken(iss, tid.ToString("D"), useJsonWebToken);

            validator(iss, token, new TokenValidationParameters()).Should().Be(iss);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Common_rejects_mismatched_tid_and_issuer(bool useJsonWebToken)
    {
        var validator = BuildValidator("https://login.microsoftonline.com/common/v2.0");
        var iss = $"https://login.microsoftonline.com/{OrgTenantA:D}/v2.0";
        var token = CreateToken(iss, OrgTenantB.ToString("D"), useJsonWebToken);

        var act = () => validator(iss, token, new TokenValidationParameters());

        act.Should().Throw<SecurityTokenInvalidIssuerException>()
            .Which.InvalidIssuer.Should().Be(iss);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public void Common_rejects_missing_or_invalid_tid(string? tid)
    {
        var validator = BuildValidator("https://login.microsoftonline.com/common/v2.0");
        var iss = $"https://login.microsoftonline.com/{OrgTenantA:D}/v2.0";
        var token = CreateToken(iss, tid, useJsonWebToken: true);

        var act = () => validator(iss, token, new TokenValidationParameters());

        act.Should().Throw<SecurityTokenInvalidIssuerException>();
    }

    [Theory]
    [InlineData("https://evil.example.com/11111111-1111-1111-1111-111111111111/v2.0")]
    [InlineData("http://login.microsoftonline.com/11111111-1111-1111-1111-111111111111/v2.0")]
    [InlineData("https://login.microsoftonline.com:8443/11111111-1111-1111-1111-111111111111/v2.0")]
    [InlineData("https://user:pass@login.microsoftonline.com/11111111-1111-1111-1111-111111111111/v2.0")]
    [InlineData("https://login.microsoftonline.com/11111111-1111-1111-1111-111111111111/v2.0?foo=bar")]
    [InlineData("https://login.microsoftonline.com/11111111-1111-1111-1111-111111111111/v2.0#frag")]
    [InlineData("https://login.microsoftonline.com/other/../11111111-1111-1111-1111-111111111111/v2.0")]
    [InlineData("https://login.microsoftonline.com/%2e%2e/11111111-1111-1111-1111-111111111111/v2.0")]
    [InlineData("https://login.microsoftonline.com//11111111-1111-1111-1111-111111111111/v2.0")]
    [InlineData("https://login.microsoftonline.com/11111111-1111-1111-1111-111111111111")]
    [InlineData("https://login.microsoftonline.com/11111111-1111-1111-1111-111111111111/v1.0")]
    public void Common_rejects_malformed_wrong_host_non_https_and_path_traversal_issuers(string badIssuer)
    {
        var validator = BuildValidator("https://login.microsoftonline.com/common/v2.0");
        var token = CreateToken(badIssuer, OrgTenantA.ToString("D"), useJsonWebToken: true);

        var act = () => validator(badIssuer, token, new TokenValidationParameters());

        act.Should().Throw<SecurityTokenInvalidIssuerException>()
            .Which.InvalidIssuer.Should().Be(badIssuer);
    }

    [Fact]
    public void Organizations_accepts_org_tenant_and_rejects_msa_consumers_tenant()
    {
        var validator = BuildValidator("https://login.microsoftonline.com/organizations/v2.0");

        var orgIss = $"https://login.microsoftonline.com/{OrgTenantA:D}/v2.0";
        validator(orgIss, CreateToken(orgIss, OrgTenantA.ToString("D"), true), new TokenValidationParameters())
            .Should().Be(orgIss);

        var msaIss = $"https://login.microsoftonline.com/{ConsumersTenant:D}/v2.0";
        var act = () => validator(msaIss, CreateToken(msaIss, ConsumersTenant.ToString("D"), true), new TokenValidationParameters());
        act.Should().Throw<SecurityTokenInvalidIssuerException>();
    }

    [Fact]
    public void Consumers_accepts_only_msa_consumers_tenant()
    {
        var validator = BuildValidator("https://login.microsoftonline.com/consumers/v2.0");

        var msaIss = $"https://login.microsoftonline.com/{ConsumersTenant:D}/v2.0";
        validator(msaIss, CreateToken(msaIss, ConsumersTenant.ToString("D"), true), new TokenValidationParameters())
            .Should().Be(msaIss);

        var orgIss = $"https://login.microsoftonline.com/{OrgTenantA:D}/v2.0";
        var act = () => validator(orgIss, CreateToken(orgIss, OrgTenantA.ToString("D"), true), new TokenValidationParameters());
        act.Should().Throw<SecurityTokenInvalidIssuerException>();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Pinned_tenant_guid_enforces_exact_tenant_and_optional_tid(bool withV2Suffix)
    {
        var authority = withV2Suffix
            ? $"https://login.microsoftonline.com/{OrgTenantA:D}/v2.0"
            : $"https://login.microsoftonline.com/{OrgTenantA:D}";
        var validator = BuildValidator(authority);

        var expectedIss = authority;
        validator(expectedIss, CreateToken(expectedIss, OrgTenantA.ToString("D"), true), new TokenValidationParameters())
            .Should().Be(expectedIss);
        validator(expectedIss, CreateToken(expectedIss, tid: null, true), new TokenValidationParameters())
            .Should().Be(expectedIss);

        var wrongTid = () => validator(expectedIss, CreateToken(expectedIss, OrgTenantB.ToString("D"), true), new TokenValidationParameters());
        wrongTid.Should().Throw<SecurityTokenInvalidIssuerException>();

        var wrongIss = withV2Suffix
            ? $"https://login.microsoftonline.com/{OrgTenantB:D}/v2.0"
            : $"https://login.microsoftonline.com/{OrgTenantB:D}";
        var wrongIssAct = () => validator(wrongIss, CreateToken(wrongIss, OrgTenantA.ToString("D"), true), new TokenValidationParameters());
        wrongIssAct.Should().Throw<SecurityTokenInvalidIssuerException>();
    }

    [Theory]
    [InlineData("https://contoso.b2clogin.com/contoso.onmicrosoft.com/B2C_1_signin/v2.0")]
    [InlineData("http://login.microsoftonline.com/common/v2.0")]
    public void An_authority_outside_the_rule_keeps_the_standard_check(string authority)
        => new MicrosoftIssuerRule().For(new ProviderOptions { Authority = authority }).Should().BeNull();

    [Fact]
    public async Task Two_issuer_rules_for_one_provider_fail_its_node()
    {
        using var provider = MicrosoftHost(services => services.AddSingleton<IIssuerRule>(new SecondRule()));

        var status = await provider.GetRequiredService<AuthProviderPlan>().Run("microsoft");

        status.Serves.Should().BeFalse();
        status.Reason.Should().Be(Koan.Core.Failures.AdapterReason.Misconfigured);
        status.Message.Should().Contain("2 issuer rules").And.Contain(nameof(MicrosoftIssuerRule)).And.Contain(nameof(SecondRule));
    }

    [Fact]
    public async Task The_seeded_microsoft_scheme_takes_the_rule_as_its_issuer_validator()
    {
        using var provider = MicrosoftHost();
        await provider.GetRequiredService<AuthProviderPlan>().Serves("microsoft");

        var monitor = provider.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>();
        var seeded = monitor.Get("microsoft");
        seeded.TokenValidationParameters.IssuerValidator.Should().NotBeNull();
    }

    private static ServiceProvider MicrosoftHost(Action<IServiceCollection>? configure = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddAuthentication();
        new MicrosoftAuthModule().Register(services);

        var authOptions = new AuthOptions
        {
            Providers = new(StringComparer.OrdinalIgnoreCase)
            {
                ["microsoft"] = new ProviderOptions
                {
                    ClientId = "ms-client",
                    ClientSecret = "ms-secret",
                }
            }
        };
        services.AddSingleton(Microsoft.Extensions.Options.Options.Create(authOptions));
        services.AddSingleton(new Koan.Core.Nodes.AdapterGraph(TimeProvider.System));
        services.AddSingleton<AuthProviderPlan>();
        configure?.Invoke(services);
        return services.BuildServiceProvider();
    }

    private sealed class SecondRule : IIssuerRule
    {
        public string ProviderId => "microsoft";
        public IssuerValidator? For(ProviderOptions provider) => (issuer, _, _) => issuer;
    }

    private static IssuerValidator BuildValidator(string authority)
    {
        var validator = new MicrosoftIssuerRule().For(new ProviderOptions { Authority = authority });
        validator.Should().NotBeNull();
        return validator!;
    }

    private static SecurityToken CreateToken(string issuer, string? tid, bool useJsonWebToken)
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var creds = new SigningCredentials(new ECDsaSecurityKey(ecdsa), SecurityAlgorithms.EcdsaSha256);
        var claims = new List<Claim> { new("sub", "user-1") };
        if (tid is not null)
            claims.Add(new Claim("tid", tid));

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = "ms-client",
            Subject = new ClaimsIdentity(claims),
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = creds,
        };

        if (useJsonWebToken)
        {
            var handler = new JsonWebTokenHandler();
            return new JsonWebToken(handler.CreateToken(descriptor));
        }

        var legacyHandler = new JwtSecurityTokenHandler();
        return legacyHandler.CreateJwtSecurityToken(descriptor);
    }
}
