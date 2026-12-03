using System.Net;
using System.Net.Http;
using AwesomeAssertions;
using Koan.Core.Failures;
using Koan.Core.Nodes;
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
    public async Task Eligible_custom_protocol_without_its_named_handler_leaves_its_node_unavailable()
    {
        using var services = CustomHost();
        var status = await services.GetRequiredService<AuthProviderPlan>().Run("account");

        status.State.Should().Be(NodeState.Unavailable);
        status.Reason.Should().Be(AdapterReason.NotInstalled);
        $"{status.Message} {status.Correction}".Should()
            .Match("*'account'*'custom'*no authentication scheme*registers scheme 'account'*disable or remove*");
    }

    [Fact]
    public async Task Connector_registered_standard_scheme_is_preserved_on_repeated_seeding()
    {
        using var services = CustomHost(registrations => registrations.AddAuthentication().AddCookie("account"));
        var plan = services.GetRequiredService<AuthProviderPlan>();
        var schemes = services.GetRequiredService<IAuthenticationSchemeProvider>();
        var original = await schemes.GetSchemeAsync("account");

        (await plan.Run("account")).State.Should().Be(NodeState.Ready);
        (await plan.Run("account")).State.Should().Be(NodeState.Ready);

        (await schemes.GetSchemeAsync("account")).Should().BeSameAs(original);
        original!.HandlerType.Should().Be(typeof(CookieAuthenticationHandler));
    }

    [Fact]
    public async Task Builtin_protocols_use_normalized_plan_and_retained_maintained_handlers()
    {
        using var services = PlanHost.Build(new AuthOptions(),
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
        var plan = services.GetRequiredService<AuthProviderPlan>();
        var schemes = services.GetRequiredService<IAuthenticationSchemeProvider>();

        (await plan.Run("openid")).State.Should().Be(NodeState.Ready);
        (await plan.Run("oauth")).State.Should().Be(NodeState.Ready);
        var oidc = await schemes.GetSchemeAsync("openid");
        var oauth = await schemes.GetSchemeAsync("oauth");
        await plan.Run("openid");
        await plan.Run("oauth");

        oidc!.HandlerType.Should().Be(typeof(OpenIdConnectHandler));
        oauth!.HandlerType.Should().Be(typeof(OAuthHandler<OAuthOptions>));
        (await schemes.GetSchemeAsync("openid")).Should().BeSameAs(oidc);
        (await schemes.GetSchemeAsync("oauth")).Should().BeSameAs(oauth);
    }

    [Fact]
    public async Task SelfHosted_oauth2_does_not_mutate_options_or_backchannel_base_address_across_requests()
    {
        using var services = PlanHost.Build(new AuthOptions(),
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

        (await services.GetRequiredService<AuthProviderPlan>().Run("self")).State.Should().Be(NodeState.Ready);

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

    private static ServiceProvider CustomHost(Action<IServiceCollection>? configure = null)
        => PlanHost.Build(new AuthOptions(),
            [new AuthProviderDefinition("account", new ProviderOptions { Type = "custom" }, Automatic: true)],
            [new TestProtocol()], configure);

    private sealed class TestProtocol : IAuthProtocol
    {
        public string Protocol => "custom";
        public IReadOnlyList<string> Validate(string providerId, ProviderOptions options) => [];
    }
}
