using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Koan.Core;
using Koan.Core.Hosting.App;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace Koan.Testing.Integration;

/// <summary>
/// Full <c>TestServer</c>-backed integration host wrapping <c>AddKoan()</c>, ambient
/// <see cref="AppHost.PushScope"/> ownership, a controllable <see cref="FakeTimeProvider"/>,
/// and one-line per-caller identity helpers via <c>X-Koan-Test-Principal</c> (TEST-0003).
/// </summary>
public sealed class KoanWebTestHost : IAsyncDisposable
{
    internal const string TestPrincipalHeader = "X-Koan-Test-Principal";

    private readonly IHost _host;
    private readonly IDisposable _scope;
    private readonly TestServer _server;
    private HttpClient? _defaultClient;
    private bool _disposed;

    private KoanWebTestHost(IHost host, IDisposable scope, TestServer server, FakeTimeProvider time)
    {
        _host = host;
        _scope = scope;
        _server = server;
        Time = time;
    }

    /// <summary>The DI container produced by the host.</summary>
    public IServiceProvider Services => _host.Services;

    /// <summary>The controllable test clock wired as the host's <see cref="TimeProvider"/>.</summary>
    public FakeTimeProvider Time { get; }

    /// <summary>Alias for <see cref="Time"/> matching <c>EntityContext.Clock</c> vocabulary.</summary>
    public FakeTimeProvider Clock => Time;

    /// <summary>The in-memory <see cref="TestServer"/> serving the application.</summary>
    public TestServer Server => _server;

    /// <summary>A default anonymous <see cref="HttpClient"/> bound to <see cref="Server"/>.</summary>
    public HttpClient Client => _defaultClient ??= CreateClient();

    /// <summary>Advance <see cref="Time"/> by <paramref name="delta"/>.</summary>
    public void AdvanceTime(TimeSpan delta) => Time.Advance(delta);

    /// <summary>Resolve a required service from <see cref="Services"/>.</summary>
    public T GetRequiredService<T>() where T : notnull => Services.GetRequiredService<T>();

    /// <summary>Create a fresh anonymous <see cref="HttpClient"/> against <see cref="Server"/>.</summary>
    public HttpClient CreateClient()
    {
        var client = _server.CreateClient();
        client.BaseAddress ??= new Uri("http://localhost");
        return client;
    }

    /// <summary>
    /// Create an <see cref="HttpClient"/> that authenticates every request as <paramref name="principal"/>
    /// via the <c>X-Koan-Test-Principal</c> test startup filter.
    /// </summary>
    public HttpClient CreateClientAs(ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var encoded = EncodePrincipal(principal);
        var handler = new TestPrincipalHandler(_server.CreateHandler(), encoded);
        return new HttpClient(handler, disposeHandler: true)
        {
            BaseAddress = new Uri("http://localhost")
        };
    }

    /// <summary>
    /// Create an <see cref="HttpClient"/> authenticated as <paramref name="subject"/> with optional
    /// <paramref name="roles"/> and <paramref name="tenantId"/>.
    /// </summary>
    public HttpClient AsUser(string subject, IEnumerable<string>? roles = null, string? tenantId = null)
        => CreateClientAs(KoanTestHost.CreatePrincipal(subject, roles, tenantId));

    /// <inheritdoc cref="AsUser"/>
    public HttpClient CreateClientAs(string subject, IEnumerable<string>? roles = null, string? tenantId = null)
        => AsUser(subject, roles, tenantId);

    /// <summary>Koan-idiomatic alias for <see cref="StartAsync"/>.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Task<KoanWebTestHost> Start(
        Action<IServiceCollection>? configureServices = null,
        IDictionary<string, string?>? settings = null,
        string environment = "Test",
        Action<IApplicationBuilder>? configureApp = null,
        DateTimeOffset? startTime = null,
        CancellationToken ct = default)
        => StartInternalAsync(configureServices, settings, environment, configureApp, startTime, Assembly.GetCallingAssembly(), ct);

    /// <summary>
    /// Boot a <c>TestServer</c>-backed <c>AddKoan()</c> host, wire <see cref="FakeTimeProvider"/> as the
    /// singleton <see cref="TimeProvider"/>, push <see cref="AppHost.PushScope"/> for the calling async flow,
    /// and attach the <c>X-Koan-Test-Principal</c> startup filter.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Task<KoanWebTestHost> StartAsync(
        Action<IServiceCollection>? configureServices = null,
        IDictionary<string, string?>? settings = null,
        string environment = "Test",
        Action<IApplicationBuilder>? configureApp = null,
        DateTimeOffset? startTime = null,
        CancellationToken ct = default)
        => StartInternalAsync(configureServices, settings, environment, configureApp, startTime, Assembly.GetCallingAssembly(), ct);

    private static Task<KoanWebTestHost> StartInternalAsync(
        Action<IServiceCollection>? configureServices,
        IDictionary<string, string?>? settings,
        string environment,
        Action<IApplicationBuilder>? configureApp,
        DateTimeOffset? startTime,
        Assembly callerAssembly,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(environment);

        var time = new FakeTimeProvider(startTime ?? DateTimeOffset.UtcNow);
        var instanceId = Guid.CreateVersion7().ToString("n");
        var applicationName = callerAssembly.GetName().Name;

        var host = Host.CreateDefaultBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.UseContentRoot(AppContext.BaseDirectory);
                if (!string.IsNullOrWhiteSpace(applicationName))
                {
                    web.UseSetting(WebHostDefaults.ApplicationKey, applicationName);
                }
                web.UseEnvironment(environment);
                web.ConfigureAppConfiguration((_, cfg) =>
                {
                    var defaults = new Dictionary<string, string?>(StringComparer.Ordinal)
                    {
                        ["Koan:Environment"] = environment,
                        ["Koan:Data:Sources:Default:Adapter"] = "inmemory",
                        ["Koan:Data:Sources:Default:ConnectionString"] = $"memory://koan-web-test-{instanceId}",
                        ["Koan:BackgroundServices:Enabled"] = "false",
                        ["Logging:LogLevel:Default"] = "Warning",
                    };
                    cfg.AddInMemoryCollection(defaults);

                    if (settings is { Count: > 0 })
                    {
                        cfg.AddInMemoryCollection(settings);
                    }
                });
                web.ConfigureServices(services =>
                {
                    services.AddKoan();
                    if (callerAssembly != typeof(KoanWebTestHost).Assembly)
                    {
                        var mvc = services.AddControllers();
                        if (!mvc.PartManager.ApplicationParts.OfType<AssemblyPart>().Any(p => p.Assembly == callerAssembly))
                        {
                            mvc.PartManager.ApplicationParts.Add(new AssemblyPart(callerAssembly));
                        }
                    }
                    configureServices?.Invoke(services);

                    // Replace TimeProvider singleton AFTER AddKoan() so EntityContext.Clock and JobScheduler
                    // observe the controllable FakeTimeProvider.
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(time);

                    // Insert outermost so the test principal is established before authentication/authorization.
                    services.Insert(0, ServiceDescriptor.Singleton<IStartupFilter, TestPrincipalStartupFilter>());
                });
                web.Configure(app =>
                {
                    configureApp?.Invoke(app);
                });
            })
            .Build();

        var scope = AppHost.PushScope(host.Services);
        return StartCoreAsync(host, scope, time, ct);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        _defaultClient?.Dispose();
        _scope.Dispose();

        Exception? stopFailure = null;
        try
        {
            await _host.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            stopFailure = ex;
        }

        try
        {
            if (_host is IAsyncDisposable asyncHost)
            {
                await asyncHost.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                _host.Dispose();
            }
        }
        catch (Exception disposeFailure) when (stopFailure is not null)
        {
            throw new AggregateException(
                "KoanWebTestHost stop and disposal both failed.",
                stopFailure,
                disposeFailure);
        }

        if (stopFailure is not null) ExceptionDispatchInfo.Capture(stopFailure).Throw();
    }

    private static async Task<KoanWebTestHost> StartCoreAsync(
        IHost host,
        IDisposable scope,
        FakeTimeProvider time,
        CancellationToken ct)
    {
        try
        {
            await host.StartAsync(ct).ConfigureAwait(false);
            var server = host.GetTestServer();
            return new KoanWebTestHost(host, scope, server, time);
        }
        catch (Exception startFailure)
        {
            scope.Dispose();
            try
            {
                if (host is IAsyncDisposable asyncHost)
                {
                    await asyncHost.DisposeAsync().ConfigureAwait(false);
                }
                else
                {
                    host.Dispose();
                }
            }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException(
                    "KoanWebTestHost startup and cleanup both failed.",
                    startFailure,
                    cleanupFailure);
            }

            throw;
        }
    }

    private static string EncodePrincipal(ClaimsPrincipal principal)
    {
        var identity = principal.Identity as ClaimsIdentity;
        var payload = new SerializedPrincipal(
            identity?.AuthenticationType ?? "Test",
            identity?.NameClaimType ?? ClaimsIdentity.DefaultNameClaimType,
            identity?.RoleClaimType ?? ClaimsIdentity.DefaultRoleClaimType,
            principal.Claims.Select(static c => new SerializedClaim(c.Type, c.Value)).ToArray());

        var json = JsonSerializer.SerializeToUtf8Bytes(payload);
        return Convert.ToBase64String(json);
    }

    private static ClaimsPrincipal? DecodePrincipal(string encoded)
    {
        if (string.IsNullOrWhiteSpace(encoded))
        {
            return null;
        }

        try
        {
            var bytes = Convert.FromBase64String(encoded);
            var payload = JsonSerializer.Deserialize<SerializedPrincipal>(bytes);
            if (payload is null)
            {
                return null;
            }

            var claims = payload.Claims.Select(static c => new Claim(c.Type, c.Value));
            var identity = new ClaimsIdentity(
                claims,
                string.IsNullOrWhiteSpace(payload.AuthenticationType) ? "Test" : payload.AuthenticationType,
                string.IsNullOrWhiteSpace(payload.NameClaimType) ? ClaimsIdentity.DefaultNameClaimType : payload.NameClaimType,
                string.IsNullOrWhiteSpace(payload.RoleClaimType) ? ClaimsIdentity.DefaultRoleClaimType : payload.RoleClaimType);
            return new ClaimsPrincipal(identity);
        }
        catch
        {
            return null;
        }
    }

    private sealed record SerializedClaim(string Type, string Value);

    private sealed record SerializedPrincipal(
        string AuthenticationType,
        string NameClaimType,
        string RoleClaimType,
        SerializedClaim[] Claims);

    private sealed class TestPrincipalHandler(HttpMessageHandler inner, string encodedPrincipal)
        : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Remove(TestPrincipalHeader);
            request.Headers.TryAddWithoutValidation(TestPrincipalHeader, encodedPrincipal);
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class TestPrincipalStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        {
            return app =>
            {
                app.Use(async (context, nextMiddleware) =>
                {
                    if (context.Request.Headers.TryGetValue(TestPrincipalHeader, out var values)
                        && DecodePrincipal(values.ToString()) is { } principal)
                    {
                        context.User = principal;
                        if (principal.Identity?.IsAuthenticated == true)
                        {
                            var scheme = principal.Identity.AuthenticationType ?? "Test";
                            context.Features.Set<IAuthenticateResultFeature>(
                                new TestAuthenticateResultFeature(
                                    AuthenticateResult.Success(new AuthenticationTicket(principal, scheme))));
                        }
                    }

                    await nextMiddleware().ConfigureAwait(false);
                });

                next(app);
            };
        }
    }

    private sealed class TestAuthenticateResultFeature(AuthenticateResult result) : IAuthenticateResultFeature
    {
        public AuthenticateResult? AuthenticateResult { get; set; } = result;
    }
}
