using System;
using System.Collections.Generic;
using System.Threading.Tasks;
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

[Embedding(Async = true)]
public sealed class DecoupledEmbedArticle : Entity
{
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
}

[Collection(nameof(DataAiHostLifecycleCollection))]
public sealed class EmbeddingWorkerDecouplingSpec
{
    [Fact]
    public async Task Disabling_embedding_worker_still_submits_embed_jobs_via_job_coordinator()
    {
        EmbeddingRegistry.RegisterTypes([typeof(DecoupledEmbedArticle)]);
        await using var host = await KoanIntegrationHost.Configure()
            .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Environment"] = "Test",
                ["Koan:Data:AI:EmbeddingWorker:Enabled"] = "false",
                ["Koan:BackgroundServices:Enabled"] = "false"
            })
            .ConfigureServices(services => services.AddKoan())
            .StartAsync(TestContext.Current.CancellationToken);

        using var _ = host.Enter();
        var article = await new DecoupledEmbedArticle
        {
            Title = "First title",
            Body = "First body"
        }.Save();

        var jobId = EmbedJob<DecoupledEmbedArticle>.MakeId(article.Id);
        var embedJob = await EmbedJob<DecoupledEmbedArticle>.Get(jobId, TestContext.Current.CancellationToken);
        embedJob.Should().NotBeNull();
        embedJob!.IsJobsManaged.Should().BeTrue();
        embedJob.Status.Should().Be(EmbedJobStatus.Pending);

        var ledger = host.Services.GetRequiredService<IJobLedger>();
        var records = await ledger.Query(
            new JobQuery(WorkType: typeof(EmbedJob<DecoupledEmbedArticle>).FullName!),
            TestContext.Current.CancellationToken);
        records.Should().ContainSingle();
        records[0].WorkId.Should().Be(jobId);
        records[0].Status.Should().Be(JobStatus.Queued);
    }

    [Fact]
    public async Task Updating_entity_with_embedding_worker_disabled_resubmits_via_job_coordinator()
    {
        EmbeddingRegistry.RegisterTypes([typeof(DecoupledEmbedArticle)]);
        await using var host = await KoanIntegrationHost.Configure()
            .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Environment"] = "Test",
                ["Koan:Data:AI:EmbeddingWorker:Enabled"] = "false",
                ["Koan:BackgroundServices:Enabled"] = "false"
            })
            .ConfigureServices(services => services.AddKoan())
            .StartAsync(TestContext.Current.CancellationToken);

        using var _ = host.Enter();
        var article = await new DecoupledEmbedArticle
        {
            Title = "Initial",
            Body = "Version 1"
        }.Save();

        var jobId = EmbedJob<DecoupledEmbedArticle>.MakeId(article.Id);
        var initialJob = await EmbedJob<DecoupledEmbedArticle>.Get(jobId, TestContext.Current.CancellationToken);
        initialJob.Should().NotBeNull();
        var initialSig = initialJob!.ContentSignature;

        article.Body = "Version 2";
        await article.Save();

        var updatedJob = await EmbedJob<DecoupledEmbedArticle>.Get(jobId, TestContext.Current.CancellationToken);
        updatedJob.Should().NotBeNull();
        updatedJob!.IsJobsManaged.Should().BeTrue();
        updatedJob.ContentSignature.Should().NotBe(initialSig);

        var ledger = host.Services.GetRequiredService<IJobLedger>();
        var records = await ledger.Query(
            new JobQuery(WorkType: typeof(EmbedJob<DecoupledEmbedArticle>).FullName!),
            TestContext.Current.CancellationToken);
        records.Should().HaveCount(2);
    }

    [Fact]
    public async Task UpsertMany_post_upsert_hook_failure_still_enqueues_embed_jobs_for_remaining_entities()
    {
        EmbeddingRegistry.RegisterTypes([typeof(DecoupledEmbedArticle)]);
        await using var host = await KoanIntegrationHost.Configure()
            .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Environment"] = "Test",
                ["Koan:Data:AI:EmbeddingWorker:Enabled"] = "false",
                ["Koan:BackgroundServices:Enabled"] = "false"
            })
            .ConfigureServices(services => services.AddKoan(() => DecoupledEmbedArticle.Lifecycle.AfterUpsert(ctx =>
            {
                if (ctx.Current.Title == "Boom")
                    throw new InvalidOperationException("Simulated post-upsert hook failure.");
            })))
            .StartAsync(TestContext.Current.CancellationToken);

        using var _ = host.Enter();
        var ct = TestContext.Current.CancellationToken;
        var first = new DecoupledEmbedArticle { Title = "Boom", Body = "First body" };
        var second = new DecoupledEmbedArticle { Title = "Good", Body = "Second body" };

        var act = () => DecoupledEmbedArticle.UpsertMany([first, second], ct);
        await act.Should().ThrowAsync<InvalidOperationException>();

        var secondJob = await EmbedJob<DecoupledEmbedArticle>.Get(EmbedJob<DecoupledEmbedArticle>.MakeId(second.Id), ct);
        secondJob.Should().NotBeNull();
        secondJob!.IsJobsManaged.Should().BeTrue();
        secondJob.Status.Should().Be(EmbedJobStatus.Pending);
    }
}
