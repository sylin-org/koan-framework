using System.Net;
using System.Net.Http;
using AwesomeAssertions;
using Koan.Web.Auth.Hosting;
using Koan.Web.Auth.Options;
using Koan.Web.Auth.Providers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OAuth;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Koan.Web.Auth.Tests;

public sealed class AuthSchemeSeederTests
{
    [Fact]
    public void Eligible_custom_protocol_without_its_named_handler_stops_startup()
    {
        using var services = Services(CustomPlan()).BuildServiceProvider();
        var act = () => AuthSchemeSeeder.Seed(services);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*'account'*'custom'*no ASP.NET authentication scheme*register scheme 'account'*disable/remove*");
    }

    [Fact]
    public async Task Connector_registered_standard_scheme_is_preserved_on_repeated_seeding()
    {
        var registrations = Services(CustomPlan());
        registrations.AddAuthentication().AddCookie("account");
        using var services = registrations.BuildServiceProvider();
        var schemes = services.GetRequiredService<IAuthenticationSchemeProvider>();
        var original = await schemes.GetSchemeAsync("account");

        AuthSchemeSeeder.Seed(services);
        AuthSchemeSeeder.Seed(services);

        (await schemes.GetSchemeAsync("account")).Should().BeSameAs(original);
        original!.HandlerType.Should().Be(typeof(CookieAuthenticationHandler));
    }

    [Fact]
    public async Task Builtin_protocols_use_normalized_plan_and_retained_maintained_handlers()
    {
        var plan = new AuthProviderPlan(Microsoft.Extensions.Options.Options.Create(new AuthOptions()),
        [
            new AuthProviderDefinition("openid", new ProviderOptions
            {
                Type = " OIDC ", Authority = "https://identity.example.test", ClientId = "client", ClientSecret = "secret"
            }, Automatic: true),
            new AuthProviderDefinition("oauth", new ProviderOptions
            {
                Type = " OAuth2 ", ClientId = "client", ClientSecret = "secret",
                AuthorizationEndpoint = "https://identity.example.test/authorize",
                TokenEndpoint = "https://identity.example.test/token",
                UserInfoEndpoint = "https://identity.example.test/userinfo"
            }, Automatic: true)
        ]);
        using var services = Services(plan).BuildServiceProvider();
        var schemes = services.GetRequiredService<IAuthenticationSchemeProvider>();

        AuthSchemeSeeder.Seed(services);
        var oidc = await schemes.GetSchemeAsync("openid");
        var oauth = await schemes.GetSchemeAsync("oauth");
        AuthSchemeSeeder.Seed(services);

        oidc!.HandlerType.Should().Be(typeof(OpenIdConnectHandler));
        oauth!.HandlerType.Should().Be(typeof(OAuthHandler<OAuthOptions>));
        (await schemes.GetSchemeAsync("openid")).Should().BeSameAs(oidc);
        (await schemes.GetSchemeAsync("oauth")).Should().BeSameAs(oauth);
    }

    [Fact]
    public async Task SelfHosted_oauth2_does_not_mutate_options_or_backchannel_base_address_across_requests()
    {
        var plan = new AuthProviderPlan(Microsoft.Extensions.Options.Options.Create(new AuthOptions()),
        [
            new AuthProviderDefinition("self", new ProviderOptions
            {
                Type = "OAuth2",
                ClientId = "client",
                ClientSecret = "secret",
                AuthorizationEndpoint = "/.testoauth/authorize",
                TokenEndpoint = "/.testoauth/token",
                UserInfoEndpoint = "/.testoauth/userinfo"
            }, Automatic: true)
        ]);
        using var services = Services(plan).BuildServiceProvider();

        AuthSchemeSeeder.Seed(services);

        var opts = services.GetRequiredService<IOptionsMonitor<OAuthOptions>>().Get("self");
        var initialBaseAddress = opts.Backchannel.BaseAddress;
        var scheme = await services.GetRequiredService<IAuthenticationSchemeProvider>().GetSchemeAsync("self");

        var http = new DefaultHttpContext();
        http.Request.Scheme = "https";
        http.Request.Host = new HostString("attacker.example.test");
        http.Request.PathBase = new PathString("/tangent");

        var redirectCtx = new RedirectContext<OAuthOptions>(
            http,
            scheme!,
            opts,
            new AuthenticationProperties(),
            "/.testoauth/authorize?client_id=client");

        await opts.Events.RedirectToAuthorizationEndpoint(redirectCtx);

        opts.TokenEndpoint.Should().Be("/.testoauth/token");
        opts.UserInformationEndpoint.Should().Be("/.testoauth/userinfo");
        opts.Backchannel.BaseAddress.Should().Be(initialBaseAddress);
        http.Response.Headers.Location.ToString().Should().StartWith("/tangent/.testoauth/authorize");
    }

    [Fact]
    public async Task SelfHostedBackchannelHandler_resolves_relative_requests_per_request_and_preserves_external_urls()
    {
        var recorder = new RecordingHandler();
        var services = new ServiceCollection();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.PathBase = new PathString("/app");
        services.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor { HttpContext = httpContext });
        using var sp = services.BuildServiceProvider();

        using var handler = new SelfHostedBackchannelHandler(recorder, sp);
        using var client = new HttpClient(handler)
        {
            BaseAddress = SelfHostedBackchannelHandler.PlaceholderBaseUri
        };

        await client.GetAsync("/.testoauth/token", TestContext.Current.CancellationToken);
        await client.GetAsync("https://external.example.test/oauth/token", TestContext.Current.CancellationToken);

        recorder.SeenUris.Should().HaveCount(2);
        recorder.SeenUris[0].ToString().Should().Be("http://localhost/app/.testoauth/token");
        recorder.SeenUris[1].ToString().Should().Be("https://external.example.test/oauth/token");
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<Uri> SeenUris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            SeenUris.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    private static ServiceCollection Services(AuthProviderPlan plan)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection().UseEphemeralDataProtectionProvider();
        services.AddAuthentication();
        services.AddSingleton(plan);
        return services;
    }

    private static AuthProviderPlan CustomPlan()
        => new(Microsoft.Extensions.Options.Options.Create(new AuthOptions()),
            [new AuthProviderDefinition("account", new ProviderOptions { Type = "custom" }, Automatic: true)],
            [new TestProtocol()]);

    private sealed class TestProtocol : IAuthProtocol
    {
        public string Protocol => "custom";
        public IReadOnlyList<string> Validate(string providerId, ProviderOptions options) => [];
    }
}
