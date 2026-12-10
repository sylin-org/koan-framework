using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Transactions;
using Koan.Tenancy;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Sse.Initialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Koan.Web.Sse.Tests;

public sealed class StreamChangesSseSpec
{
    [Fact]
    public void SseModule_declares_capability_and_registers_change_sink()
    {
        var capability = typeof(SseModule).GetCustomAttribute<ProvidesCapabilityAttribute>();
        capability.Should().NotBeNull();
        capability!.Capability.Should().Be("koan.web.sse");

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddOptions();
        new SseModule().Register(services);

        using var provider = services.BuildServiceProvider();
        provider.GetServices<IEntityChangeSink>()
            .Should().Contain(sink => sink.GetType().Name == "SseEntityChangeSink");
    }

    [Fact]
    public async Task StreamChanges_streams_committed_upserts_and_deletes_and_suppresses_rollbacks()
    {
        var dbRoot = CreateTempDbRoot();
        try
        {
            using var host = await StartTestHost(dbRoot);
            using var scope = AppHost.PushScope(host.Services);
            using var client = host.GetTestClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            using var response = await client.GetAsync(
                "/api/stream-notes/stream",
                HttpCompletionOption.ResponseHeadersRead,
                cts.Token);

            response.StatusCode.Should().Be(HttpStatusCode.OK);
            response.Content.Headers.ContentType?.MediaType.Should().Be("text/event-stream");

            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
            using var reader = new StreamReader(stream);

            // 1. Direct Save -> upserted event
            var note = new StreamNote { Title = "first-note" };
            await note.Save(cts.Token);

            var upsertEvent = await ReadNextSseEvent(reader, cts.Token);
            upsertEvent.Event.Should().Be("upserted");
            using (var doc = JsonDocument.Parse(upsertEvent.Data))
            {
                doc.RootElement.GetProperty("kind").GetString().Should().Be("upserted");
                doc.RootElement.GetProperty("key").GetString().Should().Be(note.Id);
                doc.RootElement.GetProperty("data").GetProperty("title").GetString().Should().Be("first-note");
            }

            // 2. Atomic transaction rollback -> suppressed; subsequent commit -> streamed
            var rolledBack = new StreamNote { Title = "rolled-back" };
            using (EntityContext.Transaction("sse-rollback", TransactionGuarantee.Atomic))
            {
                await rolledBack.Save(cts.Token);
                await EntityContext.Rollback(cts.Token);
            }

            var committed = new StreamNote { Title = "committed-tx" };
            using (EntityContext.Transaction("sse-commit", TransactionGuarantee.Atomic))
            {
                await committed.Save(cts.Token);
                await EntityContext.Commit(cts.Token);
            }

            var txEvent = await ReadNextSseEvent(reader, cts.Token);
            txEvent.Event.Should().Be("upserted");
            using (var doc = JsonDocument.Parse(txEvent.Data))
            {
                doc.RootElement.GetProperty("key").GetString().Should().Be(committed.Id);
                doc.RootElement.GetProperty("data").GetProperty("title").GetString().Should().Be("committed-tx");
            }

            // 3. Direct Remove -> deleted event
            await note.Remove(cts.Token);
            var deleteEvent = await ReadNextSseEvent(reader, cts.Token);
            deleteEvent.Event.Should().Be("deleted");
            using (var doc = JsonDocument.Parse(deleteEvent.Data))
            {
                doc.RootElement.GetProperty("kind").GetString().Should().Be("deleted");
                doc.RootElement.GetProperty("key").GetString().Should().Be(note.Id);
            }

            await host.StopAsync(CancellationToken.None);
        }
        finally
        {
            CleanupTempDir(dbRoot);
        }
    }

    [Fact]
    public async Task StreamChanges_isolates_tenant_scopes_and_custom_route()
    {
        var dbRoot = CreateTempDbRoot();
        try
        {
            using var host = await StartTestHost(dbRoot);
            using var scope = AppHost.PushScope(host.Services);
            using var clientA = host.GetTestClient();
            using var clientB = host.GetTestClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            clientA.DefaultRequestHeaders.Add("X-Test-Tenant", "tenant-a");
            clientB.DefaultRequestHeaders.Add("X-Test-Tenant", "tenant-b");

            using var responseA = await clientA.GetAsync("/sse/tenant-orders", HttpCompletionOption.ResponseHeadersRead, cts.Token);
            using var responseB = await clientB.GetAsync("/sse/tenant-orders", HttpCompletionOption.ResponseHeadersRead, cts.Token);

            responseA.StatusCode.Should().Be(HttpStatusCode.OK);
            responseB.StatusCode.Should().Be(HttpStatusCode.OK);

            await using var streamA = await responseA.Content.ReadAsStreamAsync(cts.Token);
            await using var streamB = await responseB.Content.ReadAsStreamAsync(cts.Token);
            using var readerA = new StreamReader(streamA);
            using var readerB = new StreamReader(streamB);

            var orderB = new TenantStreamOrder { Item = "widget-b" };
            using (Tenant.Use("tenant-b"))
            {
                await orderB.Save(cts.Token);
            }

            var orderA = new TenantStreamOrder { Item = "widget-a" };
            using (Tenant.Use("tenant-a"))
            {
                await orderA.Save(cts.Token);
            }

            var eventA = await ReadNextSseEvent(readerA, cts.Token);
            using (var docA = JsonDocument.Parse(eventA.Data))
            {
                docA.RootElement.GetProperty("key").GetString().Should().Be(orderA.Id);
                docA.RootElement.GetProperty("data").GetProperty("item").GetString().Should().Be("widget-a");
            }

            var eventB = await ReadNextSseEvent(readerB, cts.Token);
            using (var docB = JsonDocument.Parse(eventB.Data))
            {
                docB.RootElement.GetProperty("key").GetString().Should().Be(orderB.Id);
                docB.RootElement.GetProperty("data").GetProperty("item").GetString().Should().Be("widget-b");
            }

            await host.StopAsync(CancellationToken.None);
        }
        finally
        {
            CleanupTempDir(dbRoot);
        }
    }

    [Fact]
    public async Task StreamChanges_enforces_authorize_row_entity_access_and_redacts_classified_and_protected_fields()
    {
        var dbRoot = CreateTempDbRoot();
        try
        {
            using var host = await StartTestHost(
                dbRoot,
                services => services.AddScoped<EntityAccess<GuardedStreamDocument>, GuardedStreamDocumentAccess>());
            using var scope = AppHost.PushScope(host.Services);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            using var anonClient = host.GetTestClient();
            using var anonResponse = await anonClient.GetAsync("/sse/guarded-docs", HttpCompletionOption.ResponseHeadersRead, cts.Token);
            anonResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

            using var aliceClient = host.GetTestClient();
            aliceClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Test", "alice");
            using var aliceResponse = await aliceClient.GetAsync("/sse/guarded-docs", HttpCompletionOption.ResponseHeadersRead, cts.Token);
            aliceResponse.StatusCode.Should().Be(HttpStatusCode.OK);

            await using var stream = await aliceResponse.Content.ReadAsStreamAsync(cts.Token);
            using var reader = new StreamReader(stream);

            // Row owned by Bob must NEVER reach Alice.
            var bobDoc = new GuardedStreamDocument
            {
                OwnerId = "bob",
                Title = "bob-secret",
                Email = "bob@example.com",
                AdminNote = "bob-admin-note"
            };
            await bobDoc.Save(cts.Token);

            // Row owned by Alice MUST reach Alice, with [Pii] and [Access(read: is:admin)] redacted.
            var aliceDoc = new GuardedStreamDocument
            {
                OwnerId = "alice",
                Title = "alice-visible",
                Email = "alice@example.com",
                AdminNote = "alice-admin-note"
            };
            await aliceDoc.Save(cts.Token);

            var received = await ReadNextSseEvent(reader, cts.Token);
            received.Event.Should().Be("upserted");
            using (var doc = JsonDocument.Parse(received.Data))
            {
                doc.RootElement.GetProperty("key").GetString().Should().Be(aliceDoc.Id);
                var data = doc.RootElement.GetProperty("data");
                data.GetProperty("title").GetString().Should().Be("alice-visible");
                data.TryGetProperty("email", out _).Should().BeFalse("[Classified]/[Pii] field must not leak on SSE stream");
                data.TryGetProperty("adminNote", out _).Should().BeFalse("[Access] restricted field must be redacted");
            }

            await host.StopAsync(CancellationToken.None);
        }
        finally
        {
            CleanupTempDir(dbRoot);
        }
    }

    [Fact]
    public async Task StreamChanges_delivers_deleted_events_to_authorized_owner_and_withholds_from_other_users()
    {
        var dbRoot = CreateTempDbRoot();
        try
        {
            using var host = await StartTestHost(
                dbRoot,
                services => services.AddScoped<EntityAccess<GuardedStreamDocument>, GuardedStreamDocumentAccess>());
            using var scope = AppHost.PushScope(host.Services);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            var bobDoc = await new GuardedStreamDocument
            {
                OwnerId = "bob",
                Title = "bob-doc",
                Email = "bob@example.com",
                AdminNote = "bob-admin"
            }.Save(cts.Token);

            var aliceDoc = await new GuardedStreamDocument
            {
                OwnerId = "alice",
                Title = "alice-doc",
                Email = "alice@example.com",
                AdminNote = "alice-admin"
            }.Save(cts.Token);

            using var aliceClient = host.GetTestClient();
            aliceClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Test", "alice");
            using var aliceResponse = await aliceClient.GetAsync("/sse/guarded-docs", HttpCompletionOption.ResponseHeadersRead, cts.Token);
            aliceResponse.StatusCode.Should().Be(HttpStatusCode.OK);

            await using var stream = await aliceResponse.Content.ReadAsStreamAsync(cts.Token);
            using var reader = new StreamReader(stream);

            // Deleting Bob's doc must NOT be delivered to Alice.
            await bobDoc.Remove(cts.Token);

            // Deleting Alice's doc MUST be delivered to Alice as a "deleted" event.
            await aliceDoc.Remove(cts.Token);

            var deletedEvent = await ReadNextSseEvent(reader, cts.Token);
            deletedEvent.Event.Should().Be("deleted");
            using (var doc = JsonDocument.Parse(deletedEvent.Data))
            {
                doc.RootElement.GetProperty("kind").GetString().Should().Be("deleted");
                doc.RootElement.GetProperty("key").GetString().Should().Be(aliceDoc.Id);
            }

            await host.StopAsync(CancellationToken.None);
        }
        finally
        {
            CleanupTempDir(dbRoot);
        }
    }

    [Fact]
    public async Task StreamChanges_refuses_a_signed_in_caller_the_entity_does_not_admit_and_a_signed_out_one_is_challenged()
    {
        var dbRoot = CreateTempDbRoot();
        try
        {
            using var host = await StartTestHost(dbRoot);
            using var scope = AppHost.PushScope(host.Services);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(10));

            using var anonClient = host.GetTestClient();
            using var anon = await anonClient.GetAsync("/sse/admin-docs", HttpCompletionOption.ResponseHeadersRead, cts.Token);
            anon.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

            using var aliceClient = host.GetTestClient();
            aliceClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Test", "alice");
            using var alice = await aliceClient.GetAsync("/sse/admin-docs", HttpCompletionOption.ResponseHeadersRead, cts.Token);
            alice.StatusCode.Should().Be(HttpStatusCode.Forbidden);

            await host.StopAsync(CancellationToken.None);
        }
        finally
        {
            CleanupTempDir(dbRoot);
        }
    }

    private static async Task<IHost> StartTestHost(
        string dbRoot,
        Action<IServiceCollection>? configureExtraServices = null)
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
                        .AddScheme<AuthenticationSchemeOptions, HeaderTestAuthHandler>("Test", _ => { });
                    services.AddKoan();
                    services.AddKoanTransactions();
                    configureExtraServices?.Invoke(services);
                });
                web.Configure(app =>
                {
                    app.Use(async (ctx, next) =>
                    {
                        var tenant = ctx.Request.Headers["X-Test-Tenant"].ToString();
                        if (!string.IsNullOrEmpty(tenant))
                        {
                            using (Tenant.Use(tenant))
                            {
                                await next();
                            }

                            return;
                        }

                        await next();
                    });
                });
            })
            .StartAsync(TestContext.Current.CancellationToken);

        AppHost.Bind(host.Services);
        return host;
    }

    private static async Task<(string Event, string Data)> ReadNextSseEvent(
        StreamReader reader,
        CancellationToken ct)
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

    private static string CreateTempDbRoot()
    {
        var path = Path.Combine(Path.GetTempPath(), "Koan-WebSse-Tests-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CleanupTempDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup of temp sqlite files.
        }
    }

    private sealed class HeaderTestAuthHandler(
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
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, subject) };
            var identity = new ClaimsIdentity(claims, Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}

[StreamChanges]
[HostScoped]
[DataAdapter("sqlite")]
public sealed class StreamNote : Entity
{
    public string Title { get; set; } = "";
}

[Route("api/stream-notes")]
public sealed class StreamNotesController : EntityController<StreamNote>;

[StreamChanges(Route = "/sse/tenant-orders")]
[DataAdapter("sqlite")]
public sealed class TenantStreamOrder : Entity
{
    public string Item { get; set; } = "";
}

[StreamChanges(Route = "/sse/guarded-docs")]
[HostScoped]
[DataAdapter("sqlite")]
[Access(read: Access.Authenticated)]
public sealed class GuardedStreamDocument : Entity
{
    public string OwnerId { get; set; } = "";

    public string Title { get; set; } = "";

    [Pii]
    public string Email { get; set; } = "";

    [Access(read: "is:admin")]
    public string AdminNote { get; set; } = "";
}

[StreamChanges(Route = "/sse/admin-docs")]
[HostScoped]
[DataAdapter("sqlite")]
[Access(read: "is:admin")]
public sealed class AdminOnlyStreamDocument : Entity
{
    public string Title { get; set; } = "";
}

public sealed class GuardedStreamDocumentAccess: EntityAccess<GuardedStreamDocument>
{
    public override IAccessFilter<GuardedStreamDocument> Constrain(IAccessFilter<GuardedStreamDocument> q, AccessAction action)
        => q.Where(d => d.OwnerId == CurrentUserId);
}
