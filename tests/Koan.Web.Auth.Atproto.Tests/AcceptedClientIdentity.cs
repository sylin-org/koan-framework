using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Koan.Core;
using Koan.Core.Diagnostics;
using Koan.Web.Hosting;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Koan.Web.Auth.Atproto.Tests;

/// <summary>
/// WEB-0081: with nothing configured, the connector's client identity derives from the URL the application accepted,
/// and accepting another moves the client-metadata URL and the redirect on the next request, with no restart. With
/// nothing accepted either, Development derives it from the request, so an application boots before it accepts.
/// </summary>
public sealed class AcceptedClientIdentity
{
    [Fact]
    public async Task The_client_identity_follows_the_accepted_url_without_a_restart()
    {
        var store = new MemoryApplicationUrlStore("https://first.example");
        await using var host = await AtprotoHost.Start(store);

        var (clientId, redirect) = await host.Metadata();
        Assert.Equal("https://first.example/auth/atproto/client-metadata.json", clientId);
        Assert.Equal("https://first.example/auth/atproto/callback", redirect);

        await host.Services.GetRequiredService<KoanWebBaseUrl>().Accept("https://second.example", TestContext.Current.CancellationToken);

        (clientId, redirect) = await host.Metadata();
        Assert.Equal("https://second.example/auth/atproto/client-metadata.json", clientId);
        Assert.Equal("https://second.example/auth/atproto/callback", redirect);
        Assert.Equal("https://second.example", store.Value);
    }

    [Fact]
    public async Task In_production_a_stored_url_names_the_client_although_the_host_composes_before_reading_it()
    {
        await using var host = await AtprotoHost.Start(new MemoryApplicationUrlStore("https://place.example"), "Production");

        var (clientId, redirect) = await host.Metadata();

        Assert.Equal("https://place.example/auth/atproto/client-metadata.json", clientId);
        Assert.Equal("https://place.example/auth/atproto/callback", redirect);
        // Web Auth compiles its provider plan while the host composes, before the store is read: it must not refuse then.
        Assert.DoesNotContain(host.Services.GetRequiredService<IKoanRuntimeFacts>().Current.Facts,
            fact => fact.State == KoanFactState.CollectionFailed && fact.Subject.StartsWith("Sylin.Koan.Web.Auth", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task In_production_a_configured_url_that_cannot_name_a_client_leaves_the_provider_unavailable_although_a_store_is_registered()
    {
        await using var host = await AtprotoHost.Start(new MemoryApplicationUrlStore(null), "Production",
            new() { ["Koan:Web:ApplicationUrl"] = "http://www.example.com" });

        var refusal = await host.Refusal();
        Assert.True(refusal.Contains("http://www.example.com") && refusal.Contains("Koan:Web:ApplicationUrl") && refusal.Contains("ClientId")
            && !refusal.Contains("accept it"), refusal);
    }

    [Fact]
    public async Task In_production_a_store_that_holds_nothing_without_the_posture_refuses_the_start_once_it_is_read()
    {
        var start = () => AtprotoHost.Start(new MemoryApplicationUrlStore(null), "Production");

        var failure = await Assert.ThrowsAnyAsync<Exception>(start);
        Assert.Contains(Messages(failure), message =>
            message.Contains("Koan:Web:ApplicationUrl") && message.Contains("accept it") && message.Contains("ClientId"));
    }

    [Fact]
    public async Task In_production_a_stored_development_url_without_the_posture_is_nothing_accepted_and_refuses_the_start_as_that()
    {
        var start = () => AtprotoHost.Start(new MemoryApplicationUrlStore("http://127.0.0.1:5220"), "Production");

        var failure = await Assert.ThrowsAnyAsync<Exception>(start);
        Assert.Contains(Messages(failure), message =>
            message.Contains("there is none") && message.Contains("accept it") && message.Contains("ClientId"));
        Assert.DoesNotContain(Messages(failure), message => message.Contains("Correct or clear"));
    }

    [Fact]
    public async Task In_production_a_stored_development_url_with_the_posture_starts_and_a_later_accept_names_the_client()
    {
        var store = new MemoryApplicationUrlStore("http://127.0.0.1:5220", derivesUntilAccepted: true);
        await using var host = await AtprotoHost.Start(store, "Production");
        var baseUrl = host.Services.GetRequiredService<KoanWebBaseUrl>();

        Assert.Null(baseUrl.Accepted);
        Assert.True(baseUrl.DerivesFromRequests);

        await baseUrl.Accept("https://place.example", TestContext.Current.CancellationToken);

        var (clientId, _) = await host.Metadata();
        Assert.Equal("https://place.example/auth/atproto/client-metadata.json", clientId);
        Assert.Equal("https://place.example", store.Value);
    }

    [Fact]
    public async Task An_address_on_a_port_of_its_own_is_refused_before_the_store_and_the_client_stays()
    {
        var store = new MemoryApplicationUrlStore("https://place.example");
        await using var host = await AtprotoHost.Start(store, "Production");
        var baseUrl = host.Services.GetRequiredService<KoanWebBaseUrl>();

        Assert.False(baseUrl.WouldAccept("https://place.example:8443", out var problem));
        Assert.Contains("port", problem);
        var failure = await Assert.ThrowsAsync<ArgumentException>(() => baseUrl.Accept("https://place.example:8443", TestContext.Current.CancellationToken));

        Assert.Contains("https://place.example:8443", failure.Message);
        Assert.Contains("ClientId", failure.Message);
        Assert.Equal("https://place.example", store.Value);
        var (clientId, _) = await host.Metadata();
        Assert.Equal("https://place.example/auth/atproto/client-metadata.json", clientId);
    }

    [Fact]
    public async Task In_production_a_stored_address_on_a_port_of_its_own_without_the_posture_refuses_the_start_as_nothing_accepted()
    {
        var start = () => AtprotoHost.Start(new MemoryApplicationUrlStore("https://place.example:8443"), "Production");

        var failure = await Assert.ThrowsAnyAsync<Exception>(start);
        Assert.Contains(Messages(failure), message => message.Contains("there is none") && message.Contains("accept it"));
    }

    [Fact]
    public async Task In_production_a_stored_address_on_a_port_of_its_own_with_the_posture_starts_and_a_later_accept_names_the_client()
    {
        var store = new MemoryApplicationUrlStore("https://place.example:8443", derivesUntilAccepted: true);
        await using var host = await AtprotoHost.Start(store, "Production");
        var baseUrl = host.Services.GetRequiredService<KoanWebBaseUrl>();

        Assert.Null(baseUrl.Accepted);
        Assert.Equal("https://place.example:8443", store.Value);

        await baseUrl.Accept("https://place.example", TestContext.Current.CancellationToken);

        var (clientId, _) = await host.Metadata();
        Assert.Equal("https://place.example/auth/atproto/client-metadata.json", clientId);
    }

    [Fact]
    public async Task A_configured_url_on_a_port_of_its_own_leaves_the_provider_unavailable_naming_the_url_and_the_rule()
    {
        await using var host = await AtprotoHost.Start(new MemoryApplicationUrlStore(null), "Production",
            new() { ["Koan:Web:ApplicationUrl"] = "https://place.example:8443" });

        var refusal = await host.Refusal();
        Assert.True(refusal.Contains("https://place.example:8443") && refusal.Contains("no port") && refusal.Contains("Koan:Web:ApplicationUrl"),
            refusal);
    }

    [Fact]
    public async Task With_an_explicit_client_id_an_address_on_a_port_of_its_own_is_accepted_and_the_client_stays()
    {
        const string configured = "https://place.example/auth/atproto/client-metadata.json";
        var store = new MemoryApplicationUrlStore(null);
        await using var host = await AtprotoHost.Start(store, "Production",
            new() { ["Koan:Web:Auth:Providers:atproto:ClientId"] = configured });

        await host.Services.GetRequiredService<KoanWebBaseUrl>().Accept("https://place.example:8443", TestContext.Current.CancellationToken);

        Assert.Equal("https://place.example:8443", store.Value);
        var (clientId, redirect) = await host.Metadata();
        Assert.Equal(configured, clientId);
        Assert.Equal("https://place.example/auth/atproto/callback", redirect);
    }

    [Fact]
    public async Task With_the_provider_disabled_an_address_on_a_port_of_its_own_is_accepted_and_held()
    {
        var disabled = new Dictionary<string, string?> { ["Koan:Web:Auth:Providers:atproto:Enabled"] = "false" };
        var store = new MemoryApplicationUrlStore("https://place.example:8443");
        await using var host = await AtprotoHost.Start(store, "Production", disabled);
        var baseUrl = host.Services.GetRequiredService<KoanWebBaseUrl>();

        Assert.Equal("https://place.example:8443", baseUrl.Accepted);

        await baseUrl.Accept("https://place.example:9443", TestContext.Current.CancellationToken);

        Assert.Equal("https://place.example:9443", store.Value);
    }

    [Fact]
    public async Task A_sign_in_on_a_derived_origin_with_a_port_answers_the_failure_and_logs_the_correction()
    {
        var log = new WarningLog();
        await using var host = await AtprotoHost.Start(new MemoryApplicationUrlStore(null), logging: log);
        using var client = host.Client(new Uri("https://place.example:8443"));

        using var response = await client.GetAsync("/auth/atproto/challenge?identifier=alice.test&return=/", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(log.Messages, message => message.Contains("https://place.example:8443") && message.Contains("no port"));
    }

    [Fact]
    public async Task In_production_the_posture_defers_the_identity_to_the_request()
    {
        await using var host = await AtprotoHost.Start(new MemoryApplicationUrlStore(null, derivesUntilAccepted: true), "Production");

        Assert.True(host.Services.GetRequiredService<KoanWebBaseUrl>().DerivesFromRequests);
    }

    [Fact]
    public async Task With_nothing_accepted_development_derives_the_identity_from_the_request()
    {
        await using var host = await AtprotoHost.Start(new MemoryApplicationUrlStore(null));

        var (clientId, redirect) = await host.Metadata();

        Assert.Equal("http://localhost?redirect_uri=http%3A%2F%2F127.0.0.1%2Fauth%2Fatproto%2Fcallback&scope=atproto", clientId);
        Assert.Equal("http://127.0.0.1/auth/atproto/callback", redirect);
    }

    /// <summary>An in-memory Koan host (TestServer) in Development with the atproto provider and no configured base URL.</summary>
    private sealed class AtprotoHost : IAsyncDisposable
    {
        private readonly IHost _host;
        private readonly string _folder;

        private AtprotoHost(IHost host, string folder) { _host = host; _folder = folder; }

        public IServiceProvider Services => _host.Services;

        /// <summary>The provider's node, run: unavailable as misconfigured, its message and correction.</summary>
        public async Task<string> Refusal()
        {
            var node = Services.GetRequiredService<Koan.Web.Auth.Providers.IAuthProviderCatalog>().Find("atproto")!.Node;
            await node.Recheck(TestContext.Current.CancellationToken);
            Assert.Equal(Koan.Core.Nodes.NodeState.Unavailable, node.Status.State);
            Assert.Equal(Koan.Core.Failures.AdapterReason.Misconfigured, node.Status.Reason);
            return $"{node.Status.Message} {node.Status.Correction}";
        }

        public async Task<(string ClientId, string Redirect)> Metadata()
        {
            using var client = Client(new Uri("http://localhost"));
            using var response = await client.GetAsync("/auth/atproto/client-metadata.json", TestContext.Current.CancellationToken);
            response.EnsureSuccessStatusCode();
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            return (document.RootElement.GetProperty("client_id").GetString()!,
                document.RootElement.GetProperty("redirect_uris").EnumerateArray().Single().GetString()!);
        }

        public HttpClient Client(Uri origin)
        {
            var client = _host.GetTestClient();
            client.BaseAddress = origin;
            return client;
        }

        public static async Task<AtprotoHost> Start(
            IApplicationUrlStore store, string environment = "Development", Dictionary<string, string?>? extra = null, ILoggerProvider? logging = null)
        {
            // The application's store, where the connector keeps its sessions and pending authorizations.
            var folder = Path.Combine(Path.GetTempPath(), "koan-atproto-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var settings = new Dictionary<string, string?>
            {
                ["Koan:Environment"] = environment,
                ["Koan:BackgroundServices:Enabled"] = "false",
                ["Logging:LogLevel:Default"] = "Warning",
                ["Koan:Web:Auth:Providers:atproto:Scopes:0"] = "atproto",
                ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
                ["Koan:Data:Sources:Default:ConnectionString"] = $"Data Source={Path.Combine(folder, "store.sqlite")};Pooling=False",
            };
            if (extra is not null) foreach (var (key, value) in extra) settings[key] = value;

            var host = Host.CreateDefaultBuilder()
                .ConfigureWebHost(web =>
                {
                    web.UseTestServer();
                    web.UseEnvironment(environment);
                    web.UseContentRoot(AppContext.BaseDirectory);
                    web.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(settings));
                    web.ConfigureServices(services =>
                    {
                        services.AddSingleton(store);
                        if (logging is not null) services.AddSingleton(logging);
                        services.AddKoan();
                    });
                    web.Configure(_ => { });
                })
                .Build();
            try { await host.StartAsync(TestContext.Current.CancellationToken); }
            catch
            {
                // Release the AppHost lease a start that failed in module start leaves behind.
                try { await host.StopAsync(CancellationToken.None); } catch { /* the start already failed */ }
                host.Dispose();
                try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
                throw;
            }
            return new AtprotoHost(host, folder);
        }

        public async ValueTask DisposeAsync()
        {
            await _host.StopAsync(CancellationToken.None);
            _host.Dispose();
            try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
        }
    }

    private static IEnumerable<string> Messages(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            yield return current.Message;
            if (current is AggregateException aggregate)
                foreach (var inner in aggregate.InnerExceptions)
                    foreach (var message in Messages(inner)) yield return message;
        }
    }

    private sealed class WarningLog : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _messages = new();

        public IEnumerable<string> Messages => _messages;

        public ILogger CreateLogger(string categoryName) => new Logger(_messages);

        public void Dispose() { }

        private sealed class Logger(ConcurrentQueue<string> messages) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                if (logLevel >= LogLevel.Warning) messages.Enqueue(formatter(state, exception));
            }
        }
    }

    private sealed class MemoryApplicationUrlStore(string? value, bool derivesUntilAccepted = false) : IApplicationUrlStore
    {
        public string? Value { get; private set; } = value;

        public bool DerivesUntilAccepted => derivesUntilAccepted;

        public Task<string?> Load(CancellationToken ct) => Task.FromResult(Value);

        public Task Save(string applicationUrl, CancellationToken ct)
        {
            Value = applicationUrl;
            return Task.CompletedTask;
        }
    }
}
