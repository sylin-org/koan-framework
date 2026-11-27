using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AwesomeAssertions;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Routing;
using Koan.AI.Contracts.Sources;
using Koan.Core;
using Koan.Core.Hosting.App;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.AI.Web.Tests;

public sealed class AiSourcesWebSpec
{
    [Fact]
    public async Task Sources_and_select_expose_functional_vs_unavailable_endpoints_switch_live_and_return_409_for_unavailable()
    {
        using var host = await Host.CreateDefaultBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.UseContentRoot(AppContext.BaseDirectory);
                web.UseEnvironment("Test");
                web.ConfigureServices(services =>
                {
                    services.AddKoan();
                    services.AddSingleton<IAiAdapterRegistry>(new StubAdapterRegistry(
                        new StubChatAdapter("ollama-local"),
                        new StubChatAdapter("codex-cli")));
                });
                web.Configure(_ => { });
            })
            .StartAsync(TestContext.Current.CancellationToken);

        using var appScope = AppHost.PushScope(host.Services);
        try
        {
            var sourceRegistry = host.Services.GetRequiredService<IAiSourceRegistry>();
            sourceRegistry.RegisterSource(CreateChatSource("ollama-local", priority: 60));
            sourceRegistry.RegisterSource(CreateChatSource("codex-cli", priority: 31));

            var catalog = host.Services.GetRequiredService<IAiEndpointCatalog>();
            catalog.Register(new AiEndpointDescriptor(
                Id: "ollama-local",
                Name: "Ollama Local",
                ProviderFamily: "ollama",
                Transport: "local",
                State: AiEndpointState.Functional,
                Version: "0.6.0",
                Capabilities: [AiCapability.Chat],
                BaselinePriority: 60,
                Detail: "Endpoint: http://localhost:11434"));
            catalog.Register(new AiEndpointDescriptor(
                Id: "codex-cli",
                Name: "OpenAI Codex CLI",
                ProviderFamily: "openai-cli",
                Transport: "cli",
                State: AiEndpointState.Functional,
                Version: null,
                Capabilities: [AiCapability.Chat],
                BaselinePriority: 31,
                SetupHint: "Install @openai/codex"));
            catalog.Register(new AiEndpointDescriptor(
                Id: "claude-cli",
                Name: "Anthropic Claude CLI",
                ProviderFamily: "anthropic-cli",
                Transport: "cli",
                State: AiEndpointState.Unavailable,
                Version: null,
                Capabilities: [AiCapability.Chat],
                BaselinePriority: 32,
                SetupHint: "Install @anthropic-ai/claude-code and run claude auth login",
                Detail: "Claude CLI executable 'claude' was not found on PATH."));

            using var client = host.GetTestClient();

            // 1. GET /ai/sources shows functional and unavailable endpoints with SetupHint
            using var initialResponse = await client.GetAsync("/ai/sources", TestContext.Current.CancellationToken);
            initialResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            using (var doc = JsonDocument.Parse(await initialResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)))
            {
                var root = doc.RootElement;
                root.GetProperty("activeChatSource").GetString().Should().Be("ollama-local");

                var endpoints = root.GetProperty("endpoints").EnumerateArray().ToDictionary(
                    e => e.GetProperty("id").GetString()!,
                    e => e);

                endpoints.Should().ContainKeys("ollama-local", "codex-cli", "claude-cli");
                endpoints["ollama-local"].GetProperty("state").GetString().Should().Be("Functional");
                endpoints["codex-cli"].GetProperty("state").GetString().Should().Be("Functional");

                var unavailable = endpoints["claude-cli"];
                unavailable.GetProperty("state").GetString().Should().Be("Unavailable");
                unavailable.GetProperty("setupHint").GetString().Should().Contain("claude auth login");
            }

            // 2. POST /ai/sources/select for an unavailable endpoint returns 409 Conflict with SetupHint
            using var conflictResponse = await client.PostAsJsonAsync(
                "/ai/sources/select",
                new { source = "claude-cli" },
                TestContext.Current.CancellationToken);
            conflictResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);
            conflictResponse.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
            using (var doc = JsonDocument.Parse(await conflictResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)))
            {
                var root = doc.RootElement;
                root.GetProperty("status").GetInt32().Should().Be(409);
                root.GetProperty("word").GetString().Should().Be("unready");
                root.GetProperty("detail").GetString().Should().Contain("claude auth login");
                root.GetProperty("errors").GetProperty("setupHint")[0].GetString().Should().Contain("claude auth login");
            }

            // 3. POST /ai/sources/select switches live runtime selection to codex-cli
            using var selectResponse = await client.PostAsJsonAsync(
                "/ai/sources/select",
                new { source = "codex-cli" },
                TestContext.Current.CancellationToken);
            selectResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            using (var doc = JsonDocument.Parse(await selectResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)))
            {
                var root = doc.RootElement;
                root.GetProperty("activeChatSource").GetString().Should().Be("codex-cli");
                var codex = root.GetProperty("endpoints").EnumerateArray()
                    .Single(e => e.GetProperty("id").GetString() == "codex-cli");
                codex.GetProperty("isSelected").GetBoolean().Should().BeTrue();
                codex.GetProperty("priority").GetInt32().Should().Be(95);
                codex.GetProperty("baselinePriority").GetInt32().Should().Be(31);
            }

            // 4. POST /ai/sources/select { reset = true } restores baseline routing
            using var resetResponse = await client.PostAsJsonAsync(
                "/ai/sources/select",
                new { reset = true },
                TestContext.Current.CancellationToken);
            resetResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            using (var doc = JsonDocument.Parse(await resetResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)))
            {
                var root = doc.RootElement;
                root.GetProperty("activeChatSource").GetString().Should().Be("ollama-local");
                var codex = root.GetProperty("endpoints").EnumerateArray()
                    .Single(e => e.GetProperty("id").GetString() == "codex-cli");
                codex.GetProperty("isSelected").GetBoolean().Should().BeFalse();
                codex.GetProperty("priority").GetInt32().Should().Be(31);
            }
        }
        finally
        {
            await host.StopAsync(TestContext.Current.CancellationToken);
        }
    }

    private static AiSourceDefinition CreateChatSource(string id, int priority) => new()
    {
        Name = id,
        Provider = id,
        Priority = priority,
        Origin = "explicit-config",
        Capabilities = new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
        {
            [AiCapability.Chat] = new() { Model = $"{id}-model" }
        },
        Members = [new AiMemberDefinition { Name = $"{id}::primary", ConnectionString = $"http://{id}.local", Order = 0 }]
    };

    private sealed class StubAdapterRegistry(params IAiAdapter[] adapters) : IAiAdapterRegistry
    {
        public IReadOnlyList<IAiAdapter> All { get; } = adapters;

        public IAiAdapter? Get(string id)
            => All.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class StubChatAdapter(string id) : IChatAdapter
    {
        public string Id { get; } = id;
        public string Name => Id;
        public string Type => Id;
        public IAiModelManager? ModelManager => null;
        public IReadOnlySet<string> Capabilities { get; } =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { AiCapability.Chat };

        public bool CanServe(AiChatRequest request) => true;

        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);

        public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
            => Task.FromResult(new AiChatResponse { Text = "ok", FinishReason = "stop", AdapterId = Id });

        public async IAsyncEnumerable<AiChatChunk> Stream(
            AiChatRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            yield return new AiChatChunk { DeltaText = "ok", Index = 0, AdapterId = Id };
            await Task.CompletedTask;
        }
    }
}
