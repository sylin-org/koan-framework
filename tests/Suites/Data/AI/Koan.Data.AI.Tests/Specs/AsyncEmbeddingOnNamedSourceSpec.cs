using System;
using System.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.AI.Attributes;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Vector.Abstractions;
using Koan.Jobs;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.AI.Tests.Specs;

/// <summary>
/// Frontier dogfood #6 (DATA-0184): an <c>[Embedding(Async = true)]</c> Entity saved under a named, non-default source
/// queues its embedding job on the Jobs store (<c>Default</c>). The save holds a single-route operation lease on the
/// named source; the embedding hook runs as a post-commit <c>AfterUpsert</c> notification and submits a
/// <see cref="JobRecord"/> to <c>Default</c>, a second route. The lease must be released before that notification runs,
/// otherwise the save fails as a mutation that expands to a second route after the Entity already committed.
/// <para>
/// Revert: make <c>ReleaseBeforeCompletion</c> in
/// <c>src/Koan.Data.Core/Pipeline/Interceptors/EntityInterceptorPipeline.Mutations.cs</c> a no-op (return
/// <c>ValueTask.CompletedTask</c> unconditionally): the save throws the route-horizon refusal and no job is queued.
/// </para>
/// </summary>
[Collection(nameof(DataAiHostLifecycleCollection))]
public sealed class AsyncEmbeddingOnNamedSourceSpec
{
    private const string SecondarySource = "secondary";
    private const string DocumentId = "secondary-async-embed";
    private const string InMemoryAdapter = "inmemory";
    private const string EnvironmentKey = "Koan:Environment";
    private const string TestEnvironment = "Test";
    private const string DefaultAdapterKey = "Koan:Data:Sources:Default:Adapter";
    private const string SecondaryAdapterKey = "Koan:Data:Sources:" + SecondarySource + ":Adapter";

    [Fact]
    public async Task Saving_an_async_embedding_entity_on_a_named_source_queues_its_job_on_the_default_jobs_store()
    {
        var ct = TestContext.Current.CancellationToken;

        // The [Embedding] registry is populated by a source generator that does not run on this test assembly through a
        // ProjectReference, so register the type explicitly before AddKoan() wires its hooks.
        EmbeddingRegistry.RegisterTypes([typeof(SecondarySourceEmbeddingDoc)]);

        await using var host = await KoanIntegrationHost.Configure()
            .WithSetting(EnvironmentKey, TestEnvironment)
            .WithSetting(DefaultAdapterKey, InMemoryAdapter)
            .WithSetting(SecondaryAdapterKey, InMemoryAdapter)
            .ConfigureServices(services =>
            {
                services.AddKoan();
                // No Jobs worker: the submitted job must stay queued so the assertion reads what the save submitted.
                services.Configure<JobsOptions>(options => options.EnableWorker = false);
            })
            .StartAsync(ct);
        using var appScope = host.Enter();

        EmbeddingRegistry.AsyncEntityTypes.Should().Contain(typeof(SecondarySourceEmbeddingDoc),
            "the async embedding hook must be wired for this entity, or the save exercises nothing");

        using (EntityContext.Source(SecondarySource))
        {
            var save = async () => await new SecondarySourceEmbeddingDoc { Id = DocumentId, Text = "quarterly ledger notes" }.Save(ct);
            await save.Should().NotThrowAsync("the post-commit embedding hook may write the Jobs store after the save");

            (await SecondarySourceEmbeddingDoc.Get(DocumentId, ct)).Should().NotBeNull("the upsert committed on the named source");
        }

        (await SecondarySourceEmbeddingDoc.Get(DocumentId, ct)).Should().BeNull(
            "the Entity lives on the named source only, so the default source never saw the write");

        var coordinator = host.Services.GetRequiredService<IJobCoordinator>();
        var queued = await coordinator.WhereAsync(
            new JobQuery(WorkType: typeof(EmbedJob<SecondarySourceEmbeddingDoc>).FullName), ct);
        var job = queued.Should().ContainSingle("the async embedding is submitted as exactly one job").Which;
        job.Status.Should().Be(JobStatus.Queued, "no worker runs, so the submitted job waits in the queue");
        job.WorkSource.Should().Be(SecondarySource, "the job remembers the named source its Entity lives on");
    }
}

/// <summary>An asynchronously embedded Entity saved on a named, non-default source.</summary>
[Embedding(Async = true, Template = "{Text}", Model = "test-embed")]
[VectorAdapter("inmemory")]
public sealed class SecondarySourceEmbeddingDoc : Entity
{
    public string Text { get; set; } = "";
}
