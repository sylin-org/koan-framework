using System.Collections.Concurrent;
using AwesomeAssertions;
using Koan.AI;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Routing;
using Koan.AI.Contracts.Sources;
using Koan.Core;
using Koan.Data.AI.Attributes;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Jobs;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.AI.Tests;

[Collection(nameof(DataAiHostLifecycleCollection))]
public sealed class MediaAnalysisAndModelForwardingSpec : IAsyncLifetime
{
    private IntegrationHost? _host;
    private int _syncUpsertCount;
    private int _asyncUpsertCount;
    private readonly RecordingAiAdapter _adapter = new();
    private readonly TestAdapterRegistry _adapters = new();

    public async ValueTask InitializeAsync()
    {
        EmbeddingRegistry.RegisterTypes([typeof(ModelForwardedDoc)]);
        MediaAnalysisRegistry.Register(typeof(SyncMediaDoc), async: false);
        MediaAnalysisRegistry.Register(typeof(AsyncMediaDoc), async: true);

        _host = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "inmemory")
            .ConfigureServices(s =>
            {
                s.AddLogging();
                s.AddSingleton<IAiAdapterRegistry>(_adapters);
                s.AddKoan(koan =>
                {
                    koan.Data.Source("Default").Vector<ModelForwardedDoc>(space => space
                        .Name("model-forwarded")
                        .Dimensions(3)
                        .Metric(VectorMetric.Cosine)
                        .Visibility(VectorVisibility.Session));

                    SyncMediaDoc.Lifecycle.AfterUpsert(_ => Interlocked.Increment(ref _syncUpsertCount));
                    AsyncMediaDoc.Lifecycle.AfterUpsert(_ => Interlocked.Increment(ref _asyncUpsertCount));
                });
            })
            .StartAsync();

        var caps = new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
        {
            ["Embedding"] = new AiCapabilityConfig { Model = "default-embed", AutoDownload = false },
            ["Chat"] = new AiCapabilityConfig { Model = "vision-chat", AutoDownload = false },
        };
        _adapters.Add(_adapter);
        _host.Services.GetRequiredService<IAiSourceRegistry>().RegisterSource(new AiSourceDefinition
        {
            Name = "recording",
            Provider = "recording",
            Priority = 50,
            Policy = "Fallback",
            Members =
            [
                new AiMemberDefinition
                {
                    Name = "recording::inproc",
                    ConnectionString = "inproc://recording",
                    Order = 0,
                    Capabilities = caps,
                    HealthState = MemberHealthState.Healthy,
                },
            ],
            Capabilities = caps,
            Origin = "in-process",
        });
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
            await _host.DisposeAsync();
    }

    [Fact]
    public async Task Sync_media_analysis_mutates_before_single_save_without_recursion()
    {
        Volatile.Write(ref _syncUpsertCount, 0);

        var doc = new SyncMediaDoc
        {
            Id = "sync-media-1",
            Data = [1, 2, 3, 4],
        };

        await doc.Save();

        Volatile.Read(ref _syncUpsertCount).Should().Be(1,
            "synchronous [MediaAnalysis(Async = false)] must run in BeforeUpsert and never re-save in AfterUpsert");

        var loaded = await SyncMediaDoc.Get("sync-media-1");
        loaded.Should().NotBeNull();
        loaded!.AiDescription.Should().Be("vision-description");
        loaded.OcrText.Should().Be("extracted-ocr");

        var state = await MediaAnalysisState<SyncMediaDoc>.Get(MediaAnalysisState<SyncMediaDoc>.MakeId("sync-media-1"));
        state.Should().NotBeNull();
        state!.Status.Should().Be(MediaAnalysisStatus.Completed);
        state.AnalyzedVersion.Should().Be(1);
    }

    [Fact]
    public async Task Async_media_analysis_rides_Koan_Jobs_and_writes_back_without_requeueing()
    {
        Volatile.Write(ref _asyncUpsertCount, 0);

        var registry = _host!.Services.GetRequiredService<JobTypeRegistry>();
        registry.Get(typeof(MediaAnalysisJob<AsyncMediaDoc>).FullName!).Should().NotBeNull(
            "DataAiModule must contribute MediaAnalysisJob<T> via IJobTypeContributor");

        await new AsyncMediaDoc
        {
            Id = "async-media-1",
            Data = [5, 6, 7, 8],
        }.Save();

        MediaAnalysisState<AsyncMediaDoc>? state = null;
        for (var i = 0; i < 100; i++)
        {
            state = await MediaAnalysisState<AsyncMediaDoc>.Get(MediaAnalysisState<AsyncMediaDoc>.MakeId("async-media-1"));
            if (state?.Status == MediaAnalysisStatus.Completed)
                break;
            await Task.Delay(50);
        }

        state.Should().NotBeNull();
        state!.Status.Should().Be(MediaAnalysisStatus.Completed);

        var loaded = await AsyncMediaDoc.Get("async-media-1");
        loaded.Should().NotBeNull();
        loaded!.AiDescription.Should().Be("vision-description");
        loaded.OcrText.Should().Be("extracted-ocr");

        Volatile.Read(ref _asyncUpsertCount).Should().Be(2,
            "one initial save plus one write-back save suppressed against re-triggering media analysis");
    }

    [Fact]
    public async Task SemanticSearch_SearchScored_Similar_and_EmbedResult_forward_declared_Model()
    {
        var recordingPipeline = new RecordingPipeline();
        using var _ = Client.With(recordingPipeline);

        var doc = new ModelForwardedDoc { Id = "m-1", Title = "coastal lighthouse" };
        await doc.Save();
        await Vector<ModelForwardedDoc>.Save(doc.Id, [0.5f, 0.5f, 0.5f]);

        await ModelForwardedDoc.Ai.Search("lighthouse", q => q.Top(5));
        await ModelForwardedDoc.Ai.SearchScored("lighthouse", q => q.Top(5));
        await doc.Similar(limit: 5, threshold: 0.0, includeSource: true);
        var embedResult = await EntityAi.EmbedResult(doc);

        embedResult.Model.Should().Be("custom-embed-v2");
        recordingPipeline.RequestedModels.Should().HaveCountGreaterThanOrEqualTo(4);
        recordingPipeline.RequestedModels.Should().AllBe("custom-embed-v2");
    }

    private sealed class TestAdapterRegistry : IAiAdapterRegistry
    {
        private readonly List<IAiAdapter> _adapters = [];
        public IReadOnlyList<IAiAdapter> All => _adapters.ToArray();
        public IAiAdapter? Get(string id) => _adapters.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
        public void Add(IAiAdapter adapter) => _adapters.Add(adapter);
    }

    private sealed class RecordingAiAdapter : IChatAdapter, IEmbedAdapter
    {
        public string Id => "recording";
        public string Name => "recording";
        public string Type => "recording";
        public IReadOnlySet<string> Capabilities { get; } =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { AiCapability.Chat, AiCapability.Embed };

        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>(
            [
                new AiModelDescriptor { Name = "default-embed", AdapterId = Id, EmbeddingDim = 3 },
                new AiModelDescriptor { Name = "vision-chat", AdapterId = Id },
            ]);

        public bool CanServe(AiChatRequest request) => true;

        public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
        {
            var prompt = request.Messages.LastOrDefault()?.Content ?? "";
            var text = prompt.Contains("Describe", StringComparison.OrdinalIgnoreCase)
                ? "vision-description"
                : "extracted-ocr";
            return Task.FromResult(new AiChatResponse { Text = text, Model = "vision-chat" });
        }

        public async IAsyncEnumerable<AiChatChunk> Stream(AiChatRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            yield return new AiChatChunk { DeltaText = "vision-description" };
            await Task.CompletedTask;
        }

        public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
            => Task.FromResult(new AiEmbeddingsResponse
            {
                Vectors = request.Input.Select(_ => new[] { 0.5f, 0.5f, 0.5f }).ToList(),
                Dimension = 3,
                Model = request.Model ?? "default-embed",
            });
    }

    private sealed class RecordingPipeline : IAiPipeline
    {
        public ConcurrentBag<string?> RequestedModels { get; } = new();

        public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
        {
            RequestedModels.Add(request.Model);
            return Task.FromResult(new AiEmbeddingsResponse
            {
                Vectors = request.Input.Select(_ => new[] { 0.5f, 0.5f, 0.5f }).ToList(),
                Dimension = 3,
                Model = request.Model,
            });
        }

        public Task<AiChatResponse> Prompt(AiChatRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> Prompt(string message, string? model = null, AiPromptOptions? opts = null, CancellationToken ct = default) => throw new NotSupportedException();
        public IAsyncEnumerable<AiChatChunk> Stream(AiChatRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public IAsyncEnumerable<AiChatChunk> Stream(string message, string? model = null, AiPromptOptions? opts = null, CancellationToken ct = default) => throw new NotSupportedException();
    }
}

[MediaAnalysis(Analysis = MediaAnalysis.Describe | MediaAnalysis.Ocr, Async = false)]
public sealed class SyncMediaDoc : Entity
{
    public byte[] Data { get; set; } = [];
    public string? AiDescription { get; set; }
    public string? OcrText { get; set; }
}

[MediaAnalysis(Analysis = MediaAnalysis.Describe | MediaAnalysis.Ocr, Async = true)]
public sealed class AsyncMediaDoc : Entity
{
    public byte[] Data { get; set; } = [];
    public string? AiDescription { get; set; }
    public string? OcrText { get; set; }
}

[Embedding(Template = "{Title}", Model = "custom-embed-v2", Dimensions = 3)]
[VectorAdapter("inmemory")]
public sealed class ModelForwardedDoc : Entity
{
    public string Title { get; set; } = "";
}
