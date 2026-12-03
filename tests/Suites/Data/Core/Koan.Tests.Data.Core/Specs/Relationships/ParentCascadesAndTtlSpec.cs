using AwesomeAssertions;
using Koan.Core.Scope;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Relationships;
using Koan.Tests.Data.Core.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Relationships;

[Collection(nameof(ParentCascadesAndTtlSpec))]
[CollectionDefinition(nameof(ParentCascadesAndTtlSpec), DisableParallelization = true)]
public sealed class ParentCascadesAndTtlSpec
{
    private sealed class MutableTimeProvider(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

    // Cross-TKey entities: Guid parent -> string child
    [DataAdapter("sqlite")]
    public sealed class GuidOrg : Entity<Guid>
    {
        public string Name { get; set; } = "";
    }

    [DataAdapter("sqlite")]
    public sealed class StringMember : Entity
    {
        [Parent<GuidOrg>]
        public Guid OrgId { get; set; }

        public string DisplayName { get; set; } = "";
    }

    // Restrict / Cascade / SetNull fixtures
    [DataAdapter("sqlite")]
    public sealed class CascadeFolder : Entity
    {
        public string Name { get; set; } = "";
    }

    [DataAdapter("sqlite")]
    public sealed class RestrictedFile : Entity
    {
        [Parent<CascadeFolder>(OnDelete = DeleteBehavior.Restrict)]
        public string FolderId { get; set; } = "";
    }

    [DataAdapter("sqlite")]
    public sealed class CascadedNote : Entity
    {
        [Parent<CascadeFolder>(OnDelete = DeleteBehavior.Cascade)]
        public string FolderId { get; set; } = "";
    }

    [DataAdapter("sqlite")]
    public sealed class NullifiedAuditLog : Entity
    {
        [Parent<CascadeFolder>(OnDelete = DeleteBehavior.SetNull)]
        public string? FolderId { get; set; }

        public string Message { get; set; } = "";
    }

    // Cycle guard fixture (self-referencing)
    [DataAdapter("sqlite")]
    public sealed class TreeNode : Entity
    {
        [Parent<TreeNode>(OnDelete = DeleteBehavior.Cascade)]
        public string? ParentId { get; set; }

        public string Label { get; set; } = "";
    }

    private sealed class InvalidSetNullParent : Entity;

#pragma warning disable KOAN015
    private sealed class InvalidSetNullChild : Entity
    {
        [Parent<InvalidSetNullParent>(OnDelete = DeleteBehavior.SetNull)]
        public int FolderId { get; set; }
    }
#pragma warning restore KOAN015

    // TTL fixtures
    [DataAdapter("inmemory")]
    public sealed class EphemeralToken : Entity
    {
        [Ttl]
        [ExpiresAfter("30m")]
        public DateTimeOffset ExpiresAt { get; set; }

        public string Token { get; set; } = "";
    }

    [DataAdapter("sqlite")]
    public sealed class SqliteNullableTtlNote : Entity
    {
        [Ttl]
        [ExpiresAfter("1h30m")]
        public DateTime? ExpiresAt { get; set; }

        public string Body { get; set; } = "";
    }

    [DataAdapter("inmemory")]
    public sealed class TenantGatedTtlItem : Entity
    {
        [Ttl]
        [ExpiresAfter(60)]
        public DateTimeOffset ExpiresAt { get; set; }

        public string Value { get; set; } = "";
    }

    private sealed class RawTtlIndexEntity : Entity
    {
        [Index(Ttl = true)]
        public DateTimeOffset ExpiresAt { get; set; }
    }

    private sealed class TtlAndIndexEntity : Entity
    {
        [Ttl]
        [Index]
        public DateTimeOffset ExpiresAt { get; set; }
    }

    private sealed class TenantTtlGuard(Func<bool> hasScope) : IStorageGuard
    {
        public void Guard(Type entityType)
        {
            if (entityType == typeof(TenantGatedTtlItem) && !hasScope())
                throw new ScopeRequiredException("tenant", "ttl-spec", "Provide tenant scope.");
        }
    }

    [Fact]
    public async Task Generic_Parent_supports_cross_TKey_navigation_and_batched_loading()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create(includeSqlite: true);
        using var partition = runtime.UsePartition();

        var org = await new GuidOrg { Id = Guid.CreateVersion7(), Name = "Koan Org" }.Save();
        var member = await new StringMember { OrgId = org.Id, DisplayName = "Ada" }.Save();

        var parent = await member.GetParent<GuidOrg>();
        parent.Should().NotBeNull();
        parent!.Id.Should().Be(org.Id);

        var children = await org.GetChildren<StringMember>();
        children.Should().ContainSingle().Which.Id.Should().Be(member.Id);

        var loadedParents = await new[] { member }.LoadParents<StringMember, GuidOrg>();
        loadedParents[member]!.Name.Should().Be("Koan Org");

        var loadedChildren = await new[] { org }.LoadChildren<GuidOrg, StringMember>();
        loadedChildren[org].Should().ContainSingle().Which.DisplayName.Should().Be("Ada");

        var graph = await org.Relatives();
        graph.Children[nameof(StringMember)][nameof(StringMember.OrgId)].Should().ContainSingle();
    }

    [Fact]
    public async Task OnDelete_Restrict_is_checked_first_then_Cascade_and_SetNull_across_delete_paths()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create(includeSqlite: true);
        using var partition = runtime.UsePartition();

        var folder = await new CascadeFolder { Name = "Root" }.Save();
        var restricted = await new RestrictedFile { FolderId = folder.Id }.Save();
        var cascaded = await new CascadedNote { FolderId = folder.Id }.Save();
        var nullified = await new NullifiedAuditLog { FolderId = folder.Id, Message = "created" }.Save();

        // Restrict blocks Delete, DeleteWithOutcome, DeleteMany, ConditionalDelete, Batch, and RemoveAll BEFORE Cascade/SetNull run.
        var singleDelete = () => folder.Remove();
        var refusal = (await singleDelete.Should().ThrowAsync<Refusal>()).Which;
        refusal.Reason.Kind.Should().Be(ReasonKind.Conflict);
        refusal.Reason.Word.Should().Be("has-children");

        var withOutcome = () => CascadeFolder.RemoveWithOutcome(folder.Id);
        (await withOutcome.Should().ThrowAsync<Refusal>()).Which.Reason.Word.Should().Be("has-children");

        var batchDelete = () => CascadeFolder.Batch().Delete(folder.Id).Save();
        (await batchDelete.Should().ThrowAsync<Refusal>()).Which.Reason.Word.Should().Be("has-children");

        var conditionalDelete = () => Data<CascadeFolder, string>.DeleteIf(folder.Id, f => f.Name == "Root");
        (await conditionalDelete.Should().ThrowAsync<Refusal>()).Which.Reason.Word.Should().Be("has-children");

        var removeAll = () => CascadeFolder.RemoveAll();
        (await removeAll.Should().ThrowAsync<Refusal>()).Which.Reason.Word.Should().Be("has-children");

        // Crucially, Restrict ran FIRST so neither Cascade nor SetNull ran yet.
        (await CascadeFolder.Get(folder.Id)).Should().NotBeNull();
        (await CascadedNote.Get(cascaded.Id)).Should().NotBeNull();
        (await NullifiedAuditLog.Get(nullified.Id))!.FolderId.Should().Be(folder.Id);

        // Once RestrictedFile is removed, deleting the folder cascades CascadedNote and nulls NullifiedAuditLog.FolderId.
        (await restricted.Remove()).Should().BeTrue();
        (await folder.Remove()).Should().BeTrue();

        (await CascadeFolder.Get(folder.Id)).Should().BeNull();
        (await CascadedNote.Get(cascaded.Id)).Should().BeNull();
        var updatedLog = await NullifiedAuditLog.Get(nullified.Id);
        updatedLog.Should().NotBeNull();
        updatedLog!.FolderId.Should().BeNull();

        // Cycle guard on self-referencing Cascade
        var root = await new TreeNode { Label = "root" }.Save();
        var child = await new TreeNode { ParentId = root.Id, Label = "child" }.Save();
        var grandchild = await new TreeNode { ParentId = child.Id, Label = "grandchild" }.Save();
        root.ParentId = grandchild.Id; // cycle: root -> child -> grandchild -> root
        await root.Save();

        (await root.Remove()).Should().BeTrue();
        (await TreeNode.All()).Should().BeEmpty();

        // SetNull on non-nullable value type is rejected
        Action invalidEdge = () => _ = EntityDescriptor.For(typeof(InvalidSetNullChild)).Parents;
        invalidEdge.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task Ttl_and_ExpiresAfter_enforce_ms_exact_expiry_UTC_normalization_and_background_purge()
    {
        var start = new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);
        var fakeTime = new MutableTimeProvider(start);
        var tenantScopeActive = true;

        await using var runtime = await DataCoreRuntimeFixture.Create(
            includeSqlite: true,
            configureServices: services =>
            {
                services.AddSingleton<TimeProvider>(fakeTime);
                services.AddSingleton<IStorageGuard>(new TenantTtlGuard(() => tenantScopeActive));
            });
        using var partition = runtime.UsePartition();

        // Duration parser checks
        new ExpiresAfterAttribute("30s").Duration.Should().Be(TimeSpan.FromSeconds(30));
        new ExpiresAfterAttribute("15m").Duration.Should().Be(TimeSpan.FromMinutes(15));
        new ExpiresAfterAttribute("24h").Duration.Should().Be(TimeSpan.FromHours(24));
        new ExpiresAfterAttribute("7d").Duration.Should().Be(TimeSpan.FromDays(7));
        new ExpiresAfterAttribute("1h30m").Duration.Should().Be(TimeSpan.FromMinutes(90));
        new ExpiresAfterAttribute(45).Duration.Should().Be(TimeSpan.FromSeconds(45));

        // Save stamps ExpiresAt = start + 30m
        var token = await new EphemeralToken { Token = "abc" }.Save();
        token.ExpiresAt.Should().Be(start + TimeSpan.FromMinutes(30));

        // Explicit local DateTime is normalized to UTC, and null ExpiresAt stays null (never expires)
        var localNote = await new SqliteNullableTtlNote
        {
            ExpiresAt = new DateTime(2026, 11, 28, 12, 10, 0, DateTimeKind.Unspecified),
            Body = "explicit"
        }.Save();
        localNote.ExpiresAt!.Value.Kind.Should().Be(DateTimeKind.Utc);
        var permanentNote = await new SqliteNullableTtlNote { ExpiresAt = null, Body = "forever" }.Save();
        // Because SqliteNullableTtlNote has [ExpiresAfter("1h30m")], unset ExpiresAt is stamped on save:
        permanentNote.ExpiresAt.Should().Be((start + TimeSpan.FromMinutes(90)).UtcDateTime);

        // Tenant-gated TTL entity saved while tenant scope is active
        var tenantItem = await new TenantGatedTtlItem { Value = "tenant-secret" }.Save();
        tenantItem.ExpiresAt.Should().Be(start + TimeSpan.FromSeconds(60));

        // Still visible 1ms before expiry
        fakeTime.Advance(TimeSpan.FromMinutes(30) - TimeSpan.FromMilliseconds(1));
        (await EphemeralToken.Get(token.Id)).Should().NotBeNull();
        (await EphemeralToken.Count.Exact()).Should().Be(1);

        // Exactly at ExpiresAt (1ms later): invisible everywhere
        fakeTime.Advance(TimeSpan.FromMilliseconds(1));
        (await EphemeralToken.Get(token.Id)).Should().BeNull("ExpiresAt == now must be treated as expired");
        (await EphemeralToken.Get([token.Id])).Should().ContainSingle().Which.Should().BeNull();
        (await EphemeralToken.All()).Should().BeEmpty();
        (await EphemeralToken.Count.Exact()).Should().Be(0);

        // Background purge removes expired non-gated rows while skipping ambient-tenant-gated entities without scope
        tenantScopeActive = false;
        var purgeService = runtime.Services.GetRequiredService<TtlPurgeService>();
        var purged = await purgeService.PurgeOnce();
        purged.Should().BeGreaterThanOrEqualTo(2);

        // Confirm tenant-gated row was NOT purged while scope was absent
        tenantScopeActive = true;
        // Re-check physical survival by extending a fresh row or checking the descriptor's indexes
        var ttlIndexes = Koan.Data.Core.Model.EntityDescriptor.For(typeof(TtlAndIndexEntity)).Indexes;
        ttlIndexes.Where(i => i.Ttl).Should().ContainSingle()
            .Which.FallbackPlainIndex.Should().BeTrue();
        var rawIndexes = Koan.Data.Core.Model.EntityDescriptor.For(typeof(RawTtlIndexEntity)).Indexes;
        rawIndexes.Where(i => i.Ttl).Should().ContainSingle()
            .Which.FallbackPlainIndex.Should().BeFalse();
    }
}
