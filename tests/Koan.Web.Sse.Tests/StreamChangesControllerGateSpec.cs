using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Tenancy;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Koan.Web.Sse.Tests;

/// <summary>
/// The change stream is a minimal-API endpoint outside the MVC filter pipeline, so the entity controller's own
/// authorization declaration is copied onto it: a controller that requires an authenticated caller closes its stream to
/// an anonymous one.
/// </summary>
public sealed class StreamChangesControllerGateSpec
{
    [Fact]
    public async Task A_controller_authorize_declaration_closes_its_stream_to_an_anonymous_caller()
    {
        var dbRoot = Path.Combine(Path.GetTempPath(), "Koan-WebSse-Tests-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dbRoot);
        try
        {
            using var host = await StartTestHost(dbRoot);
            using var scope = AppHost.PushScope(host.Services);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(10));

            using var anonymousClient = host.GetTestClient();
            using var anonymous = await anonymousClient.GetAsync(
                "/api/gated-stream-notes/stream", HttpCompletionOption.ResponseHeadersRead, cts.Token);
            anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

            using var signedInClient = host.GetTestClient();
            signedInClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Test", "reader");
            using var signedIn = await signedInClient.GetAsync(
                "/api/gated-stream-notes/stream", HttpCompletionOption.ResponseHeadersRead, cts.Token);
            signedIn.StatusCode.Should().Be(HttpStatusCode.OK);

            await host.StopAsync(CancellationToken.None);
        }
        finally
        {
            try { if (Directory.Exists(dbRoot)) Directory.Delete(dbRoot, recursive: true); } catch { }
        }
    }

    private static async Task<IHost> StartTestHost(string dbRoot)
    {
        var sqlitePath = Path.Combine(dbRoot, "data.sqlite");

        var host = await Host.CreateDefaultBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.UseContentRoot(AppContext.BaseDirectory);
                web.UseEnvironment("Test");
                web.UseSetting("Koan:Data:Sqlite:ConnectionString", $"Data Source={sqlitePath}");
                web.ConfigureServices(services =>
                {
                    services.AddAuthentication("Test")
                        .AddScheme<AuthenticationSchemeOptions, ControllerGateAuthHandler>("Test", _ => { });
                    services.AddKoan();
                });
                web.Configure(_ => { });
            })
            .StartAsync(TestContext.Current.CancellationToken);

        AppHost.Bind(host.Services);
        return host;
    }

    private sealed class ControllerGateAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var header = Request.Headers.Authorization.ToString();
            if (!header.StartsWith("Test ", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var subject = header["Test ".Length..].Trim();
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, subject)], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}

[StreamChanges]
[HostScoped]
[DataAdapter("sqlite")]
public sealed class GatedStreamNote : Entity
{
    public string Title { get; set; } = "";
}

[Route("api/gated-stream-notes")]
[Microsoft.AspNetCore.Authorization.Authorize]
public sealed class GatedStreamNotesController : EntityController<GatedStreamNote>;
