using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Core.Scope;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Tenancy;
using Koan.Web.Authorization;
using Koan.Web.Hooks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Koan.Web.Sse.Tests;

/// <summary>
/// A removal that carries no row cannot be tested against a row filter, so a change stream delivers it only to a caller
/// whose read scope is open and unfiltered; a caller a request-option hook narrows never receives it.
/// </summary>
public sealed class StreamChangesRemovalScopeSpec
{
    [Fact]
    public async Task A_removal_without_a_row_is_withheld_from_a_narrowed_caller_and_delivered_to_an_unrestricted_one()
    {
        var dbRoot = Path.Combine(Path.GetTempPath(), "Koan-WebSse-Tests-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dbRoot);
        try
        {
            using var host = await StartTestHost(dbRoot);
            using var scope = AppHost.PushScope(host.Services);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(10));

            using var narrowedClient = host.GetTestClient();
            narrowedClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Test", "narrow");
            using var narrowed = await narrowedClient.GetAsync("/sse/scoped-removals", HttpCompletionOption.ResponseHeadersRead, cts.Token);
            narrowed.StatusCode.Should().Be(HttpStatusCode.OK);

            using var openClient = host.GetTestClient();
            openClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Test", "open");
            using var open = await openClient.GetAsync("/sse/scoped-removals", HttpCompletionOption.ResponseHeadersRead, cts.Token);
            open.StatusCode.Should().Be(HttpStatusCode.OK);

            await using var narrowedStream = await narrowed.Content.ReadAsStreamAsync(cts.Token);
            await using var openStream = await open.Content.ReadAsStreamAsync(cts.Token);
            using var narrowedReader = new StreamReader(narrowedStream);
            using var openReader = new StreamReader(openStream);

            // A removal whose row is unknown: only the key reaches the stream.
            var sink = host.Services.GetServices<IEntityChangeSink>().Single(item => item.GetType().Name == "SseEntityChangeSink");
            await sink.OnChanged(new EntityChange(
                typeof(ScopedRemovalDocument),
                "gone-1",
                null,
                EntityChangeKind.Deleted,
                Array.Empty<ScopeBinding>()), cts.Token);

            // A later row inside the narrowed caller's scope proves what the narrowed stream carries first.
            var inside = await new ScopedRemovalDocument { Region = "eu", Title = "inside" }.Save(cts.Token);

            var openFirst = await ReadNextSseEvent(openReader, cts.Token);
            openFirst.Event.Should().Be("deleted");
            using (var doc = JsonDocument.Parse(openFirst.Data))
            {
                doc.RootElement.GetProperty("key").GetString().Should().Be("gone-1");
            }

            var narrowedFirst = await ReadNextSseEvent(narrowedReader, cts.Token);
            narrowedFirst.Event.Should().Be("upserted", "a removal with no row cannot be proven inside a narrowed caller's scope");
            using (var doc = JsonDocument.Parse(narrowedFirst.Data))
            {
                doc.RootElement.GetProperty("key").GetString().Should().Be(inside.Id);
            }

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
                        .AddScheme<AuthenticationSchemeOptions, RemovalScopeAuthHandler>("Test", _ => { });
                    services.AddKoan();
                    services.AddSingleton<IRequestOptionsHook<ScopedRemovalDocument>, NarrowToEuHook>();
                });
                web.Configure(_ => { });
            })
            .StartAsync(TestContext.Current.CancellationToken);

        AppHost.Bind(host.Services);
        return host;
    }

    private static async Task<(string Event, string Data)> ReadNextSseEvent(StreamReader reader, CancellationToken ct)
    {
        string? eventName = null;
        var dataLines = new List<string>();

        while (true)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null)
            {
                throw new EndOfStreamException("SSE stream ended before the expected event arrived.");
            }

            if (line.Length == 0)
            {
                if (dataLines.Count > 0)
                {
                    return (eventName ?? "message", string.Join('\n', dataLines));
                }

                eventName = null;
                continue;
            }

            if (line.StartsWith(':'))
            {
                continue;
            }

            if (line.StartsWith("event: ", StringComparison.Ordinal))
            {
                eventName = line["event: ".Length..];
            }
            else if (line.StartsWith("data: ", StringComparison.Ordinal))
            {
                dataLines.Add(line["data: ".Length..]);
            }
        }
    }

    private sealed class RemovalScopeAuthHandler(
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

    private sealed class NarrowToEuHook : IRequestOptionsHook<ScopedRemovalDocument>
    {
        public int Order => 0;

        public Task OnBuildingOptions(HookContext<ScopedRemovalDocument> ctx, QueryOptions opts)
        {
            if (ctx.User.FindFirst(ClaimTypes.NameIdentifier)?.Value == "narrow")
            {
                opts.AddPredicate<ScopedRemovalDocument>(document => document.Region == "eu");
            }

            return Task.CompletedTask;
        }
    }
}

[StreamChanges(Route = "/sse/scoped-removals")]
[HostScoped]
[DataAdapter("sqlite")]
[Access(read: Access.Authenticated)]
public sealed class ScopedRemovalDocument : Entity
{
    public string Region { get; set; } = "";

    public string Title { get; set; } = "";
}
