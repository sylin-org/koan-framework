using AwesomeAssertions;
using Koan.Core;
using Koan.Data.AI.Attributes;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Jobs;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.AI.Tests;

/// <summary>
/// T5: the embedding and media-analysis plans belong to the host that composed them. An Entity one host declares is
/// hooked, queued and reported by that host only; a second host alive at the same time never sees it.
/// </summary>
/// <remarks>
/// The fixtures are private nested types, so Entity discovery cannot bring them to a host: each host has exactly what its
/// own composition declared.
/// </remarks>
[Collection(nameof(DataAiHostLifecycleCollection))]
public sealed class HostOwnedAiPlansSpec
{
    [Embedding(Async = true, Template = "{Text}")]
    private sealed class OnlyInHostA : Entity
    {
        public string Text { get; set; } = "";
    }

    [MediaAnalysis(Analysis = MediaAnalysis.Describe, Async = true)]
    private sealed class MediaOnlyInHostA : Entity
    {
        public string? AiDescription { get; set; }
    }

    [Fact]
    public async Task A_declaration_in_one_host_is_not_seen_and_does_not_run_in_another()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var hostA = await StartHost("memory://ai-plans-host-a",
            koan => koan.Data.Embedding<OnlyInHostA>().MediaAnalysis<MediaOnlyInHostA>(), ct);
        await using var hostB = await StartHost("memory://ai-plans-host-b", _ => { }, ct);

        var embeddingA = hostA.Services.GetRequiredService<EmbeddingPlan>();
        var embeddingB = hostB.Services.GetRequiredService<EmbeddingPlan>();
        embeddingA.Types.Should().Contain(typeof(OnlyInHostA));
        embeddingA.AsyncTypes.Should().Contain(typeof(OnlyInHostA));
        embeddingB.Types.Should().NotContain(typeof(OnlyInHostA), "host B never declared it");
        embeddingB.Should().NotBeSameAs(embeddingA);

        var mediaA = hostA.Services.GetRequiredService<MediaAnalysisPlan>();
        var mediaB = hostB.Services.GetRequiredService<MediaAnalysisPlan>();
        mediaA.Types.Should().Contain(typeof(MediaOnlyInHostA));
        mediaB.Types.Should().NotContain(typeof(MediaOnlyInHostA), "host B never declared it");

        HasLifecycle<OnlyInHostA>(hostA).Should().BeTrue("host A closed the embedding hook");
        HasLifecycle<OnlyInHostA>(hostB).Should().BeFalse("host B has no embedding hook for an Entity it never declared");
        HasLifecycle<MediaOnlyInHostA>(hostB).Should().BeFalse();

        using (hostA.Enter())
        {
            var saved = await new OnlyInHostA { Id = "shared", Text = "only host A embeds this" }.Save(ct);
            (await EmbedJob<OnlyInHostA>.Get(EmbedJob<OnlyInHostA>.MakeId(saved.Id), ct))
                .Should().NotBeNull("host A's hook queued the async embedding");
        }

        using (hostB.Enter())
        {
            var saved = await new OnlyInHostA { Id = "shared", Text = "host B only stores this" }.Save(ct);
            (await EmbedJob<OnlyInHostA>.Get(EmbedJob<OnlyInHostA>.MakeId(saved.Id), ct))
                .Should().BeNull("host B composed no embedding for this Entity, so its save queues nothing");
        }
    }

    [Fact]
    public async Task A_declaration_after_composition_is_refused()
    {
        var ct = TestContext.Current.CancellationToken;
        KoanApplicationBuilder? captured = null;
        await using var host = await StartHost("memory://ai-plans-late", koan => captured = koan, ct);

        var late = () => captured!.Data.Embedding<OnlyInHostA>();

        late.Should().Throw<InvalidOperationException>().WithMessage("*OnlyInHostA embedding*");
        host.Services.GetRequiredService<EmbeddingPlan>().Types.Should().NotContain(typeof(OnlyInHostA));
    }

    private static bool HasLifecycle<TEntity>(IntegrationHost host)
        => host.Services.GetRequiredService<IDataDiagnostics>()
            .GetLifecyclePlansSnapshot()
            .Any(info => info.EntityType.EndsWith(typeof(TEntity).Name, StringComparison.Ordinal)
                && info.HandlerCounts.TryGetValue("after-upsert", out var count) && count > 0);

    private static Task<IntegrationHost> StartHost(string connectionString, Action<KoanApplicationBuilder> declare, CancellationToken ct)
        => KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "inmemory")
            .WithSetting("Koan:Data:Sources:Default:ConnectionString", connectionString)
            .WithSetting("Koan:Data:AI:EmbeddingWorker:Enabled", "false")
            .ConfigureServices(services =>
            {
                services.AddLogging();
                services.AddKoan(declare);
                // No Jobs worker: a queued embedding stays queued so the spec reads what the save submitted.
                services.Configure<JobsOptions>(options => options.EnableWorker = false);
            })
            .Start(ct);
}
