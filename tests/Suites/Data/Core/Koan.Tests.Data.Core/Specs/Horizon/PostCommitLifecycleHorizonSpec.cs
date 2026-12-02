using Koan.Data.Core.Model;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Lifecycle;
using Koan.Tests.Data.Core.Support;

namespace Koan.Tests.Data.Core.Specs.Horizon;

/// <summary>
/// Frontier dogfood #6 (DATA-0184): a committed single-route write releases its operation lease before its post-commit
/// lifecycle notifications run, so an <c>AfterUpsert</c> / <c>AfterRemove</c> hook can write a different source (the
/// <c>[Embed(Async = true)]</c> job submitted to <c>Default</c>) instead of failing as a mutation that expands to a second
/// route after the Entity already saved.
/// </summary>
[Collection(nameof(PostCommitLifecycleHorizonSpec))]
[CollectionDefinition(nameof(PostCommitLifecycleHorizonSpec), DisableParallelization = true)]
public sealed class PostCommitLifecycleHorizonSpec
{
    // Two adapters, so two physical routes: InMemory ("inmemory\nDefault") and the Json directory.
    [DataAdapter("inmemory")]
    public sealed class HorizonDocument : Entity
    {
        public string Title { get; set; } = "";
    }

    [DataAdapter("json")]
    public sealed class HorizonAudit : Entity
    {
        public string Subject { get; set; } = "";

        public string Event { get; set; } = "";
    }

    private static async ValueTask AuditUpsert(EntityLifecycleContext<HorizonDocument> context)
        => await new HorizonAudit { Subject = context.Current.Id, Event = "upserted" }.Save();

    private static async ValueTask AuditRemove(EntityLifecycleContext<HorizonDocument> context)
        => await new HorizonAudit { Subject = context.Current.Id, Event = "removed" }.Save();

    [Fact]
    public async Task An_AfterUpsert_hook_writes_another_source_after_the_save()
    {
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(configureServices: _ =>
            HorizonDocument.Lifecycle.AfterUpsert(AuditUpsert));
        using var partition = runtime.UsePartition();

        var saved = await new HorizonDocument { Title = "draft" }.Save();

        (await HorizonDocument.Get(saved.Id)).Should().NotBeNull();
        (await HorizonAudit.All()).Should().ContainSingle(audit => audit.Subject == saved.Id && audit.Event == "upserted");
    }

    [Fact]
    public async Task An_AfterRemove_hook_writes_another_source_after_the_delete()
    {
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(configureServices: _ =>
            HorizonDocument.Lifecycle.AfterRemove(AuditRemove));
        using var partition = runtime.UsePartition();

        var saved = await new HorizonDocument { Title = "draft" }.Save();
        (await saved.Remove()).Should().BeTrue();

        (await HorizonDocument.Get(saved.Id)).Should().BeNull();
        (await HorizonAudit.All()).Should().ContainSingle(audit => audit.Subject == saved.Id && audit.Event == "removed");
    }
}
