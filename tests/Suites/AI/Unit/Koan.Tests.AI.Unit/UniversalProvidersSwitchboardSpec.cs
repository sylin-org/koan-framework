using Koan.Storage.Streams;
using System.ComponentModel;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using Koan.AI;
using Koan.AI.Cli;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Sources;
using Koan.AI.Testing;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.AI;
using Koan.Data.AI.Attributes;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Routing;
using Koan.Data.Vector;
using Koan.Storage.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Tests.AI.Unit;

public sealed class UniversalProvidersSwitchboardSpec : IDisposable
{
    private readonly List<string> _tempDirs = [];

    public void Dispose()
    {
        foreach (var dir in _tempDirs)
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup of temp test directories.
            }
        }
    }

    public sealed class SwitchboardDataItem : Entity
    {
        public string Label { get; set; } = string.Empty;
    }

    [Embed("{Title}")]
    public sealed class SwitchboardBareEmbedDoc : Entity
    {
        public string Title { get; set; } = string.Empty;
    }

    public sealed record SwitchboardVerdict(
        [property: Description("Short status label")] string Label,
        [property: Description("Confidence score between 0 and 1")] double Score);

    [Fact]
    public async Task Providers_Data_selects_inmemory_or_json_and_rejects_unreferenced_provider_with_guidance()
    {
        var jsonDir = CreateTempDir("koan-switchboard-json");

        // 1. Select inmemory explicitly via Koan:Providers:Data (beats Json priority 0).
        using (var host = await StartHost(new Dictionary<string, string?>
        {
            ["Koan:Providers:Data"] = "inmemory",
            ["Koan:Data:Json:DirectoryPath"] = jsonDir
        }))
        using (AppHost.PushScope(host.Services))
        {
            host.Services.GetRequiredService<DataDefaultProviderPlan>().ProviderId.Should().Be("inmemory");

            var saved = await new SwitchboardDataItem { Id = "item-1", Label = "ephemeral" }.Save(TestContext.Current.CancellationToken);
            saved.Id.Should().Be("item-1");

            var loaded = await SwitchboardDataItem.Get("item-1", TestContext.Current.CancellationToken);
            loaded.Should().NotBeNull();
            loaded!.Label.Should().Be("ephemeral");

            Directory.GetFiles(jsonDir, "*.json", SearchOption.AllDirectories).Should().BeEmpty();
        }

        // 2. Select json explicitly via Koan:Providers:Data and confirm persistence on disk.
        using (var host = await StartHost(new Dictionary<string, string?>
        {
            ["Koan:Providers:Data"] = "json",
            ["Koan:Data:Json:DirectoryPath"] = jsonDir
        }))
        using (AppHost.PushScope(host.Services))
        {
            host.Services.GetRequiredService<DataDefaultProviderPlan>().ProviderId.Should().Be("json");

            await new SwitchboardDataItem { Id = "item-2", Label = "persisted" }.Save(TestContext.Current.CancellationToken);

            var loaded = await SwitchboardDataItem.Get("item-2", TestContext.Current.CancellationToken);
            loaded.Should().NotBeNull();
            loaded!.Label.Should().Be("persisted");

            Directory.GetFiles(jsonDir, "*.json", SearchOption.AllDirectories).Should().NotBeEmpty();
        }

        // 3. Reject unreferenced provider with corrective guidance naming available providers.
        using (var host = await StartHost(new Dictionary<string, string?>
        {
            ["Koan:Providers:Data"] = "mongodb"
        }, startHost: false))
        {
            var act = () => host.Services.GetRequiredService<DataDefaultProviderPlan>();

            act.Should().Throw<InvalidOperationException>()
                .WithMessage("*mongodb*unavailable*reference the connector*Available providers:*inmemory*json*");
        }
    }

    [Fact]
    public async Task Providers_Storage_and_zero_profile_single_provider_auto_election_work_without_profiles()
    {
        // 1. Zero-profile single Local provider auto-elects without Koan:Storage:Profiles.
        using (var host = await StartHost(
            new Dictionary<string, string?>(),
            configureServices: services => services.AddSingleton<IBlobStore>(
                new StubStorageProvider("local-stub", StorageProviderPlacement.Local))))
        {
            var storage = host.Services.GetRequiredService<IStorageService>();
            using var content = new MemoryStream("local-payload"u8.ToArray());
            var stored = await storage.Put("", "", "note.txt", content, "text/plain", TestContext.Current.CancellationToken);

            stored.Provider.Should().Be("local-stub");
            stored.Container.Should().Be("default");
        }

        // 2. Zero-profile single Remote provider auto-elects without Koan:Storage:Profiles.
        using (var host = await StartHost(
            new Dictionary<string, string?>(),
            configureServices: services => services.AddSingleton<IBlobStore>(
                new StubStorageProvider("remote-stub", StorageProviderPlacement.Remote))))
        {
            var storage = host.Services.GetRequiredService<IStorageService>();
            using var content = new MemoryStream("remote-payload"u8.ToArray());
            var stored = await storage.Put("", "", "blob.txt", content, "text/plain", TestContext.Current.CancellationToken);

            stored.Provider.Should().Be("remote-stub");
            stored.Container.Should().Be("default");
        }

        // 3. Koan:Providers:Storage selects among multiple providers without Koan:Storage:Profiles.
        using (var host = await StartHost(
            new Dictionary<string, string?>
            {
                ["Koan:Providers:Storage"] = "remote-stub"
            },
            configureServices: services =>
            {
                services.AddSingleton<IBlobStore>(new StubStorageProvider("local-stub", StorageProviderPlacement.Local));
                services.AddSingleton<IBlobStore>(new StubStorageProvider("remote-stub", StorageProviderPlacement.Remote));
            }))
        {
            var storage = host.Services.GetRequiredService<IStorageService>();
            using var content = new MemoryStream("switched-payload"u8.ToArray());
            var stored = await storage.Put("", "", "asset.bin", content, "application/octet-stream", TestContext.Current.CancellationToken);

            stored.Provider.Should().Be("remote-stub");
            stored.Container.Should().Be("default");
        }

        // 4. Unknown Koan:Providers:Storage rejects with corrective guidance.
        using (var host = await StartHost(
            new Dictionary<string, string?>
            {
                ["Koan:Providers:Storage"] = "s3-missing"
            },
            configureServices: services => services.AddSingleton<IBlobStore>(
                new StubStorageProvider("local-stub", StorageProviderPlacement.Local)),
            startHost: false))
        {
            var act = () => host.StartAsync(TestContext.Current.CancellationToken);

            (await act.Should().ThrowAsync<InvalidOperationException>())
                .WithMessage("*s3-missing*local-stub*");
        }
    }

    [Fact]
    public async Task Providers_Ai_and_Ai_Imagine_split_Chat_Understand_Imagine_and_Embed_and_ImageGen_is_refused()
    {
        var claudeExe = CreateDummyExecutable("claude");
        var onnxModelPath = FindOnnxModelPath();

        // 1. Namespaced "Ai": "anthropic-cli" + "Ai.Imagine": "gemini" with functional ONNX embedder.
        var cliRunner = new RecordingClaudeCliRunner();
        await using var geminiHttp = await GeminiImagineWire.Start();

        using (var host = await StartAiSwitchboardHost(
            claudeExe,
            onnxModelPath,
            cliRunner,
            geminiHttp,
            new Dictionary<string, string?>
            {
                ["Koan:Providers:Ai"] = "anthropic-cli",
                ["Koan:Providers:Ai.Imagine"] = "gemini"
            }))
        using (AppHost.PushScope(host.Services))
        {
            Ai.Sources.Active().Should().Be("anthropic-cli");
            Ai.Sources.Active("Imagine").Should().Be("gemini");

            var chatTrace = await Ai.Traced(() => Ai.Chat("Report system health", TestContext.Current.CancellationToken));
            chatTrace.Value.Should().Be("anthropic-cli chat reply");
            chatTrace.Receipt.Steps.Should().Contain(s => s.Kind == "Chat" && s.Provider == "anthropic-cli");

            var understandTrace = await Ai.Traced(() => Ai.Understand<SwitchboardVerdict>(
                "All sensors nominal.",
                ct: TestContext.Current.CancellationToken));
            understandTrace.Value.Label.Should().Be("nominal");
            understandTrace.Value.Score.Should().BeApproximately(0.97, 0.001);
            understandTrace.Receipt.Steps.Should().Contain(s =>
                s.Name == $"Understand<{nameof(SwitchboardVerdict)}>" && s.Kind == "Chat" && s.Provider == "anthropic-cli");
            cliRunner.StructuredCalls.Should().Be(1);

            var imagineTrace = await Ai.Traced(() => Ai.ImagineArtifact(
                "Sunlit greenhouse diagram",
                ct: TestContext.Current.CancellationToken));
            imagineTrace.Value.ContentType.Should().Be("image/png");
            imagineTrace.Value.Data.Should().Equal(GeminiImagineWire.SamplePng);
            imagineTrace.Receipt.Steps.Should().Contain(s => s.Kind == "Imagine" && s.Provider == "gemini");
            geminiHttp.ImagineRequests.Should().Be(1);

            // anthropic-cli is chat-only, so Ai.Embed must NOT route to anthropic-cli or gemini;
            // priority-60 ONNX remains elected for Embedding.
            var vector = await Ai.Embed("greenhouse humidity telemetry", TestContext.Current.CancellationToken);
            vector.Length.Should().Be(384);
            geminiHttp.EmbedRequests.Should().Be(0);

            Ai.Sources.Active(AiCapability.Embed).Should().Be("onnx");
        }

        // 2. Koan:Providers:Ai.ImageGen names no verb: it is refused with the verbs as its correction and elects nothing.
        var aliasCliRunner = new RecordingClaudeCliRunner();
        await using var aliasGeminiHttp = await GeminiImagineWire.Start();

        using (var host = await StartAiSwitchboardHost(
            claudeExe,
            onnxModelPath,
            aliasCliRunner,
            aliasGeminiHttp,
            new Dictionary<string, string?>
            {
                ["Koan:Providers:Ai"] = "anthropic-cli",
                ["Koan:Providers:Ai.ImageGen"] = "gemini"
            }))
        {
            var facts = host.Services.GetRequiredService<Koan.Core.Diagnostics.IKoanRuntimeFacts>().Current.Facts;
            var refused = facts.Should().ContainSingle(fact => fact.Code == "ai.elected.imagegen").Subject;
            refused.State.Should().Be(Koan.Core.Diagnostics.KoanFactState.Rejected);
            refused.Correction.Should().Contain("'ImageGen' is not an AI verb").And.Contain("Imagine");
            facts.Should().ContainSingle(fact => fact.Code == "ai.elected.imagine")
                .Which.ReasonCode.Should().NotBe("configured");
        }

        // 3. Setting "Ai.Imagine": "anthropic-cli" fails closed naming usable Imagine sources.
        var failCliRunner = new RecordingClaudeCliRunner();
        await using var failGeminiHttp = await GeminiImagineWire.Start();

        using (var host = await StartAiSwitchboardHost(
            claudeExe,
            onnxModelPath,
            failCliRunner,
            failGeminiHttp,
            new Dictionary<string, string?>
            {
                ["Koan:Providers:Ai"] = "anthropic-cli",
                ["Koan:Providers:Ai.Imagine"] = "anthropic-cli"
            }))
        using (AppHost.PushScope(host.Services))
        {
            // The host starts: the misconfiguration is Imagine's verdict, and the call fails with its correction.
            var act = () => Ai.ImagineArtifact("Terraced orchard banner", ct: TestContext.Current.CancellationToken);

            (await act.Should().ThrowAsync<InvalidOperationException>())
                .WithMessage("*anthropic-cli*does not support capability 'Imagine'*Usable sources for 'Imagine'*gemini*");
            failGeminiHttp.ImagineRequests.Should().Be(0);
        }
    }

    /// <summary>A non-zero embedding of <paramref name="width"/>: a cosine space refuses a zero vector, so a width
    /// check must not fail on that instead.</summary>
    private static float[] Unit(int width) => Enumerable.Repeat(1f, width).ToArray();

    [Fact]
    public async Task Bare_Embed_attribute_derives_384_for_InMemory_and_Onnx_and_1536_for_OpenAI()
    {
        var onnxModelPath = FindOnnxModelPath();

        // SwitchboardBareEmbedDoc reaches every host through this assembly's generated Entity discovery.
        // 1. InMemory elected -> 384 dimensions.
        using (var host = await StartHost(
            new Dictionary<string, string?>
            {
                ["Koan:Providers:Data"] = "inmemory",
                ["Koan:Data:VectorDefaults:DefaultProvider"] = "inmemory",
                ["Koan:Data:AI:EmbeddingWorker:Enabled"] = "false",
                ["Koan:Ai:AutoDiscoveryEnabled"] = "false"
            },
            configureServices: services => services.AddInMemoryAi()))
        using (AppHost.PushScope(host.Services))
        {
            await Vector<SwitchboardBareEmbedDoc>.Save("doc-inmem", Unit(384), ct: TestContext.Current.CancellationToken);

            var wrongWidth = () => Vector<SwitchboardBareEmbedDoc>.Save("doc-wrong", Unit(1536), ct: TestContext.Current.CancellationToken);
            await wrongWidth.Should().ThrowAsync<Exception>();
        }

        // 2. ONNX elected -> 384 dimensions.
        using (var host = await StartHost(new Dictionary<string, string?>
        {
            ["Koan:Providers:Data"] = "inmemory",
            ["Koan:Data:VectorDefaults:DefaultProvider"] = "inmemory",
            ["Koan:Data:AI:EmbeddingWorker:Enabled"] = "false",
            ["Koan:Ai:AutoDiscoveryEnabled"] = "false",
            ["Koan:Ai:Onnx:ModelPath"] = onnxModelPath,
            ["Koan:Ai:Onnx:ModelName"] = "all-MiniLM-L6-v2"
        }))
        using (AppHost.PushScope(host.Services))
        {
            await Vector<SwitchboardBareEmbedDoc>.Save("doc-onnx", Unit(384), ct: TestContext.Current.CancellationToken);

            var wrongWidth = () => Vector<SwitchboardBareEmbedDoc>.Save("doc-wrong", Unit(1536), ct: TestContext.Current.CancellationToken);
            await wrongWidth.Should().ThrowAsync<Exception>();
        }

        // 3. OpenAI elected (with Onnx also functional, switched via Koan:Providers:Ai.Embed = "openai") -> 1536 dimensions.
        using (var host = await StartHost(new Dictionary<string, string?>
        {
            ["Koan:Providers:Data"] = "inmemory",
            ["Koan:Data:VectorDefaults:DefaultProvider"] = "inmemory",
            ["Koan:Data:AI:EmbeddingWorker:Enabled"] = "false",
            ["Koan:Ai:AutoDiscoveryEnabled"] = "false",
            ["Koan:Ai:Onnx:ModelPath"] = onnxModelPath,
            ["Koan:Ai:Onnx:ModelName"] = "all-MiniLM-L6-v2",
            ["Koan:Ai:OpenAI:ApiKey"] = "sk-openai-test",
            ["Koan:Providers:Ai.Embed"] = "openai"
        }))
        using (AppHost.PushScope(host.Services))
        {
            await Vector<SwitchboardBareEmbedDoc>.Save("doc-openai", Unit(1536), ct: TestContext.Current.CancellationToken);

            var wrongWidth = () => Vector<SwitchboardBareEmbedDoc>.Save("doc-wrong", Unit(384), ct: TestContext.Current.CancellationToken);
            await wrongWidth.Should().ThrowAsync<Exception>();
        }
    }

    private async Task<IHost> StartAiSwitchboardHost(
        string claudeExe,
        string onnxModelPath,
        RecordingClaudeCliRunner cliRunner,
        GeminiImagineWire geminiHttp,
        Dictionary<string, string?> overrides,
        bool startHost = true)
    {
        var settings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Koan:Providers:Data"] = "inmemory",
            ["Koan:Data:AI:EmbeddingWorker:Enabled"] = "false",
            ["Koan:Ai:AutoDiscoveryEnabled"] = "false",
            ["Koan:Ai:AnthropicCli:Executable"] = claudeExe,
            ["Koan:Ai:Anthropic:ApiKey"] = "sk-ant-test",
            ["Koan:Ai:AnthropicCli:Model"] = "claude-sonnet-4-5",
            ["Koan:Ai:Gemini:ApiKey"] = "gm-test-key",
            ["Koan:Ai:Gemini:BaseUrl"] = geminiHttp.BaseUrl,
            ["Koan:Ai:Gemini:ImageModel"] = "imagen-3.0-generate-002",
            ["Koan:Ai:Onnx:ModelPath"] = onnxModelPath,
            ["Koan:Ai:Onnx:ModelName"] = "all-MiniLM-L6-v2"
        };

        foreach (var (k, v) in overrides)
        {
            settings[k] = v;
        }

        return await StartHost(
            settings,
            configureServices: services =>
            {
                services.AddSingleton<ICliProcessRunner>(cliRunner);
            },
            startHost: startHost);
    }

    private async Task<IHost> StartHost(
        Dictionary<string, string?> settings,
        Action<IServiceCollection>? configureServices = null,
        bool startHost = true)
    {
        // A test host never runs as Production, where automatic provisioning is refused, owns a fresh content root and
        // holds its periodic workers (as KoanIntegrationHost).
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = "Test",
            ContentRootPath = CreateTempDir("koan-switchboard-root")
        });
        // Discovery probes localhost AI services and waits out their connect timeouts (about 4 s a host): none of these
        // specs is about discovery, and the AI cells that need an election configure their sources explicitly.
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Koan:BackgroundServices:Enabled"] = "false",
            ["Koan:Ai:AutoDiscoveryEnabled"] = "false",
        });
        builder.Configuration.AddInMemoryCollection(settings);
        configureServices?.Invoke(builder.Services);
        builder.Services.AddKoan();

        var host = builder.Build();
        if (startHost)
        {
            await host.StartAsync(TestContext.Current.CancellationToken);
        }

        return host;
    }

    private string CreateTempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        _tempDirs.Add(dir);
        return dir;
    }

    private string CreateDummyExecutable(string toolName)
    {
        var dir = CreateTempDir($"koan-cli-{toolName}");
        var fileName = OperatingSystem.IsWindows() ? $"{toolName}.exe" : toolName;
        var path = Path.Combine(dir, fileName);
        File.WriteAllBytes(path, "dummy-binary"u8.ToArray());

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    private static string FindOnnxModelPath([CallerFilePath] string sourceFile = "")
    {
        foreach (var seed in new[] { Path.GetDirectoryName(sourceFile), Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            if (string.IsNullOrWhiteSpace(seed)) continue;
            var dir = new DirectoryInfo(seed);
            while (dir is not null)
            {
                var candidate = Path.Combine(dir.FullName, "assets", "models", "all-MiniLM-L6-v2", "model_quantized.onnx");
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                dir = dir.Parent;
            }
        }

        throw new FileNotFoundException("Could not locate assets/models/all-MiniLM-L6-v2/model_quantized.onnx.");
    }

    private sealed class StubStorageProvider(string name, StorageProviderPlacement placement) : IBlobStore
    {
        public string Name { get; } = name;
        public StorageProviderPlacement Placement { get; } = placement;

        public async Task<WrittenObject> Write(ContainerName container, ObjectKey key, HashedContent content, string? contentType, CancellationToken ct = default)
        {
            await content.CopyToAsync(Stream.Null, ct);
            return WrittenObject.Unstated;
        }

        public Task<Stream> OpenRead(ContainerName container, ObjectKey key, CancellationToken ct = default)
            => Task.FromResult<Stream>(new MemoryStream());

        public Task<ObjectStat?> Head(ContainerName container, ObjectKey key, CancellationToken ct = default)
            => Task.FromResult<ObjectStat?>(null);

        public Task<bool> Delete(ContainerName container, ObjectKey key, CancellationToken ct = default)
            => Task.FromResult(true);
    }

    private sealed class RecordingClaudeCliRunner : ICliProcessRunner
    {
        private readonly ScriptedCliRunner _scripted;

        public RecordingClaudeCliRunner() => _scripted = new ScriptedCliRunner(Answer);

        public int ChatCalls { get; private set; }
        public int StructuredCalls { get; private set; }

        public Task<CliProcess> Start(CliProcessRequest request, CancellationToken ct = default)
            => _scripted.Start(request, ct);

        private CliScript Answer(CliProcessRequest request)
        {
            if (request.Arguments.Contains("--version"))
            {
                return new CliScript(0, "claude 2.0.0");
            }

            if (request.Arguments.Contains("--json-schema"))
            {
                StructuredCalls++;
                return new CliScript(
                    0,
                    """{"type":"result","structured_output":{"label":"nominal","score":0.97},"usage":{"input_tokens":12,"output_tokens":6}}""");
            }

            ChatCalls++;
            return new CliScript(
                0,
                """{"type":"result","result":"anthropic-cli chat reply","usage":{"input_tokens":10,"output_tokens":5}}""");
        }
    }

    // Gemini's REST wire on a loopback server: the model listing the node reads at startup, and an image answer for
    // generateContent. Any other call (an embedding) is unscripted and fails.
    private sealed class GeminiImagineWire : IAsyncDisposable
    {
        public static readonly byte[] SamplePng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

        private readonly AiWireServer _server;

        private GeminiImagineWire(AiWireServer server) => _server = server;

        public string BaseUrl => _server.BaseUrl;

        public int ImagineRequests => _server.Exchanges.Count(static e => e.Method == "POST" && e.Path.EndsWith(":generateContent", StringComparison.Ordinal));

        public int EmbedRequests => _server.Exchanges.Count(static e => e.Path.Contains("embed", StringComparison.OrdinalIgnoreCase));

        public static async Task<GeminiImagineWire> Start()
        {
            var server = await AiWireServer.Start(TestContext.Current.CancellationToken);
            var image = $$"""
                {
                  "modelVersion": "imagen-3.0-generate-002",
                  "candidates": [ { "content": { "parts": [ { "inlineData": { "mimeType": "image/png", "data": "{{Convert.ToBase64String(SamplePng)}}" } } ] } } ]
                }
                """;
            server.Handle(static e => e.Method == "GET", static _ => AiWireResponse.Json("""{"models":[]}"""));
            server.Handle(static e => e.Method == "POST" && e.Path.EndsWith(":generateContent", StringComparison.Ordinal), _ => AiWireResponse.Json(image));
            return new GeminiImagineWire(server);
        }

        public ValueTask DisposeAsync() => _server.DisposeAsync();
    }
}
