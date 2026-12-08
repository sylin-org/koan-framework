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
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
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

        await plan.Serves("account");
        await plan.Serves("account");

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

        await plan.Serves("openid");
        await plan.Serves("oauth");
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
        using var services = PlanHost.Build(new AuthOptions(), [SelfHostedOAuth()]);

        await services.GetRequiredService<AuthProviderPlan>().Serves("self");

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
    public async Task A_self_hosted_provider_has_no_route_and_is_ready_once_the_host_has_bound_an_address()
    {
        var server = new BoundServer();
        var lifetime = new StartingLifetime();
        using var services = PlanHost.Build(new AuthOptions(), [SelfHostedOAuth()], configure: s =>
        {
            s.AddSingleton<IServer>(server);
            s.AddSingleton<IHostApplicationLifetime>(lifetime);
        });
        var plan = services.GetRequiredService<AuthProviderPlan>();
        var node = plan.Find("self")!.Node;
        node.Route.Should().BeNull("a self-hosted provider is this application: there is no network route to declare");
        node.Http.Should().BeNull();

        var running = plan.Run("self");
        await Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken);
        running.IsCompleted.Should().BeFalse("while the host is starting, readiness waits for it to have started");
        node.Status.Serves.Should().BeFalse();

        server.Bind("http://127.0.0.1:5080");
        lifetime.Start();
        (await running).Serves.Should().BeTrue();
    }

    [Fact]
    public async Task A_self_hosted_provider_whose_host_started_without_an_address_is_unreachable()
    {
        using var services = PlanHost.Build(new AuthOptions(), [SelfHostedOAuth()],
            configure: s => s.AddSingleton<IServer>(new BoundServer()));

        var status = await services.GetRequiredService<AuthProviderPlan>().Run("self");

        status.Serves.Should().BeFalse();
        status.Reason.Should().Be(AdapterReason.Unreachable);
        status.Message.Should().Contain("has not bound an address yet");
        status.Correction.Should().Contain("ASPNETCORE_URLS");
    }

    [Theory]
    [InlineData("Development", null, true)]
    [InlineData("Staging", null, true)]
    [InlineData("Production", null, false)]
    [InlineData("Production", "true", true)]
    public async Task An_http_authority_is_refused_in_Production_unless_the_host_accepts_the_magic(
        string environment, string? allowMagic, bool serves)
    {
        using var services = PlanHost.Build(new AuthOptions(),
        [
            new AuthProviderDefinition("plain", new ProviderOptions
            {
                Type = "oidc", Authority = "http://identity.example.test", ClientId = "client", ClientSecret = "secret"
            }, Automatic: true)
        ], configure: registrations =>
        {
            registrations.AddSingleton<IHostEnvironment>(new HostingEnvironment { EnvironmentName = environment });
            registrations.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["Koan:AllowMagicInProduction"] = allowMagic }).Build());
        });
        var status = await services.GetRequiredService<AuthProviderPlan>().Run("plain");

        if (serves)
        {
            status.State.Should().Be(NodeState.Ready);
            services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("plain").RequireHttpsMetadata.Should().BeFalse();
        }
        else
        {
            status.Reason.Should().Be(AdapterReason.Misconfigured);
            $"{status.Message} {status.Correction}".Should().Contain("plain http").And.Contain("Koan:AllowMagicInProduction");
        }
    }

    [Fact]
    public async Task Each_scheme_sends_its_back_channel_through_the_node_bound_client()
    {
        using var services = PlanHost.Build(new AuthOptions(),
        [
            new AuthProviderDefinition("openid", new ProviderOptions
            {
                Type = "oidc", Authority = "https://identity.example.test", ClientId = "client", ClientSecret = "secret"
            }, Automatic: true)
        ]);
        var plan = services.GetRequiredService<AuthProviderPlan>();
        await plan.Serves("openid");

        var node = plan.Find("openid")!.Node;
        node.Route.Should().Be("https://identity.example.test");
        node.Http.Should().NotBeNull();
        node.Http!.HasCredential.Should().BeTrue("the node's client holds the secret; the protocol's body carries it");
        node.Declaration.Profile.Http!.CredentialHeader.Should().BeNull("no header ever carries a provider's client secret");
        services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("openid").BackchannelHttpHandler
            .Should().NotBeNull().And.NotBeOfType<HttpClientHandler>();
    }

    [Fact]
    public async Task SelfHostedBackchannelHandler_sends_relative_requests_to_the_bound_address_and_preserves_external_urls()
    {
        var recorder = new RecordingHandler();
        var httpContext = new DefaultHttpContext();
        httpContext.Request.PathBase = new PathString("/app");
        using var sp = SelfHostedServices(httpContext, "http://+:5080");

        using var handler = new SelfHostedBackchannelHandler(ProviderHttp.Default, sp, TimeProvider.System) { InnerHandler = recorder };
        using var client = new HttpClient(handler) { BaseAddress = SelfHostedBackchannelHandler.PlaceholderBaseUri };

        await client.GetAsync("/.testoauth/token", TestContext.Current.CancellationToken);
        await client.GetAsync("/app/.testoauth/userinfo", TestContext.Current.CancellationToken);
        await client.GetAsync("https://external.example.test/oauth/token", TestContext.Current.CancellationToken);

        recorder.SeenUris.Select(u => u.ToString()).Should().Equal(
            "http://localhost:5080/app/.testoauth/token",
            "http://localhost:5080/app/.testoauth/userinfo",
            "https://external.example.test/oauth/token");
    }

    [Fact]
    public async Task SelfHostedBackchannelHandler_without_a_bound_address_fails_correctively()
    {
        using var sp = SelfHostedServices(new DefaultHttpContext());
        using var handler = new SelfHostedBackchannelHandler(ProviderHttp.Default, sp, TimeProvider.System) { InnerHandler = new RecordingHandler() };
        using var client = new HttpClient(handler) { BaseAddress = SelfHostedBackchannelHandler.PlaceholderBaseUri };

        var send = () => client.GetAsync("/.testoauth/.well-known/openid-configuration", TestContext.Current.CancellationToken);

        await send.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*'/.testoauth/.well-known/openid-configuration'*has not bound an address yet*UseUrls*");
    }

    [Fact]
    public async Task SelfHostedBackchannelHandler_reads_the_urls_its_own_host_configures_and_never_a_neighbour_s()
    {
        var recorder = new RecordingHandler();
        using var configured = SelfHostedServices(new DefaultHttpContext(), new Dictionary<string, string?> { ["urls"] = "http://+:5181" });
        using var unconfigured = SelfHostedServices(new DefaultHttpContext(), new Dictionary<string, string?>());
        using var configuredHandler = new SelfHostedBackchannelHandler(ProviderHttp.Default, configured, TimeProvider.System) { InnerHandler = recorder };
        using var unconfiguredHandler = new SelfHostedBackchannelHandler(ProviderHttp.Default, unconfigured, TimeProvider.System) { InnerHandler = new RecordingHandler() };
        using var configuredClient = new HttpClient(configuredHandler) { BaseAddress = SelfHostedBackchannelHandler.PlaceholderBaseUri };
        using var unconfiguredClient = new HttpClient(unconfiguredHandler) { BaseAddress = SelfHostedBackchannelHandler.PlaceholderBaseUri };

        await configuredClient.GetAsync("/.testoauth/token", TestContext.Current.CancellationToken);
        var send = () => unconfiguredClient.GetAsync("/.testoauth/token", TestContext.Current.CancellationToken);

        recorder.SeenUris.Select(u => u.ToString()).Should().Equal("http://localhost:5181/.testoauth/token");
        await send.Should().ThrowAsync<InvalidOperationException>("the urls were configured in the other host only")
            .WithMessage("*has not bound an address yet*");
    }

    private static AuthProviderDefinition SelfHostedOAuth() => new("self", new ProviderOptions
    {
        Type = "OAuth2",
        ClientId = "client",
        ClientSecret = "secret",
        AuthorizationEndpoint = "/.testoauth/authorize",
        TokenEndpoint = "/.testoauth/token",
        UserInfoEndpoint = "/.testoauth/userinfo"
    }, Automatic: true);

    private sealed class StartingLifetime : IHostApplicationLifetime
    {
        private readonly CancellationTokenSource _started = new();
        public CancellationToken ApplicationStarted => _started.Token;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void Start() => _started.Cancel();
        public void StopApplication() { }
    }

    private static ServiceProvider SelfHostedServices(HttpContext context, params string[] addresses)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor { HttpContext = context });
        services.AddSingleton<IServer>(new BoundServer(addresses));
        return services.BuildServiceProvider();
    }

    // A host whose server has bound nothing yet, with its own configuration.
    private static ServiceProvider SelfHostedServices(HttpContext context, IDictionary<string, string?> settings)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor { HttpContext = context });
        services.AddSingleton<IServer>(new BoundServer());
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        return services.BuildServiceProvider();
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
