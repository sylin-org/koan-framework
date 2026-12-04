using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Relationships;
using Koan.Data.Core.Routing;
using Koan.Data.Core.Scope;
using Koan.Data.Core.Stores;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.StorageOverlays;

/// <summary>
/// DATA-0183 rule 3 (trap 3) and audit finding 8: a delete whose Cascade or SetNull edge would write a read-only Entity
/// refuses before anything is deleted, and <c>DemandDeleteAdmissible</c> refuses in order: the parent's source ceiling,
/// then the parent's own read-only policy (RO1), then the cascade (RO2).
/// </summary>
public sealed class ReadOnlyCascadeSpec
{
    private const string LockedSource = "Locked";

    [Fact]
    public async Task A_cascade_to_a_read_only_child_refuses_and_deletes_nothing()
    {
        await using var host = await StartInMemory();
        using var scope = host.Enter();
        var ct = TestContext.Current.CancellationToken;
        var parent = await Data<CascadeParent, string>.Upsert(new CascadeParent { Name = "parent" }, ct);
        var child = new LockedCascadeChild { ParentId = parent.Id };
        await Seed(host, child, ct);

        var refusal = (await Deleting<CascadeParent>(parent.Id)
            .Should().ThrowAsync<StorageReadOnlyException>()).Which;

        refusal.Entity.Should().Be(nameof(CascadeParent));
        refusal.CascadeEntity.Should().Be(nameof(LockedCascadeChild));
        refusal.ReasonCode.Should().Be(StoragePolicyCodes.ReadOnlyEntity);
        refusal.Message.Should().Be(
            $"{StoragePolicyCodes.ReadOnlyRefused}: deleting {nameof(CascadeParent)} would cascade to " +
            $"{nameof(LockedCascadeChild)} records, and {nameof(LockedCascadeChild)} is read-only on source 'Default' " +
            $"([Storage(ReadOnly = true)] on {nameof(LockedCascadeChild)}); nothing was deleted. " +
            "Set Koan:Data:Sources:Default:ReadOnly=false to write it on this source, or remove ReadOnly from [Storage].");
        (await Data<CascadeParent, string>.Get(parent.Id, ct)).Should().NotBeNull();
        (await Data<LockedCascadeChild, string>.Get(child.Id, ct)).Should().NotBeNull();
    }

    [Fact]
    public async Task A_set_null_on_a_read_only_child_refuses_and_changes_nothing()
    {
        await using var host = await StartInMemory();
        using var scope = host.Enter();
        var ct = TestContext.Current.CancellationToken;
        var parent = await Data<NullingParent, string>.Upsert(new NullingParent { Name = "parent" }, ct);
        var child = new LockedNulledChild { ParentId = parent.Id };
        await Seed(host, child, ct);

        var refusal = (await Deleting<NullingParent>(parent.Id)
            .Should().ThrowAsync<StorageReadOnlyException>()).Which;

        refusal.CascadeEntity.Should().Be(nameof(LockedNulledChild));
        refusal.Message.Should().Contain($"deleting {nameof(NullingParent)} would set null on {nameof(LockedNulledChild)} records");
        (await Data<NullingParent, string>.Get(parent.Id, ct)).Should().NotBeNull();
        (await Data<LockedNulledChild, string>.Get(child.Id, ct))!.ParentId.Should().Be(parent.Id);
    }

    [Fact]
    public async Task A_cascade_to_a_writable_child_still_cascades()
    {
        await using var host = await StartInMemory();
        using var scope = host.Enter();
        var ct = TestContext.Current.CancellationToken;
        var parent = await Data<OpenParent, string>.Upsert(new OpenParent { Name = "parent" }, ct);
        var child = await Data<OpenCascadeChild, string>.Upsert(new OpenCascadeChild { ParentId = parent.Id }, ct);

        (await Data<OpenParent, string>.Delete(parent.Id, ct)).Should().BeTrue();

        (await Data<OpenParent, string>.Get(parent.Id, ct)).Should().BeNull();
        (await Data<OpenCascadeChild, string>.Get(child.Id, ct)).Should().BeNull();
    }

    [Fact]
    public async Task A_child_behind_an_access_read_only_ceiling_is_not_an_overlay_refusal()
    {
        await using var host = await StartInMemory();
        using var scope = host.Enter();
        var ct = TestContext.Current.CancellationToken;
        var parent = await Data<CeilingChildParent, string>.Upsert(new CeilingChildParent { Name = "parent" }, ct);

        // 04 section 4: read-only-source-access is for projections only. With no child rows to write, the delete
        // proceeds exactly as it did before the overlay existed.
        (await Data<CeilingChildParent, string>.Delete(parent.Id, ct)).Should().BeTrue();

        (await Data<CeilingChildParent, string>.Get(parent.Id, ct)).Should().BeNull();
    }

    [Fact]
    public async Task The_parents_source_ceiling_refuses_before_the_cascade_check()
    {
        await using var host = await StartInMemory();
        using var scope = host.Enter();

        await Deleting<CeilingParent>("any-id").Should().ThrowAsync<DataSourcePolicyException>();
    }

    [Fact]
    public async Task The_parents_own_read_only_policy_refuses_before_the_cascade_check()
    {
        await using var host = await StartInMemory();
        using var scope = host.Enter();

        var refusal = (await Deleting<LockedParent>("any-id")
            .Should().ThrowAsync<StorageReadOnlyException>()).Which;

        refusal.Entity.Should().Be(nameof(LockedParent));
        refusal.CascadeEntity.Should().BeNull("the parent's own refusal (RO1) precedes the cascade refusal (RO2)");
    }

    private static Func<Task> Deleting<TParent>(string id)
        where TParent : class, IEntity<string>
        => () => Data<TParent, string>.Delete(id, TestContext.Current.CancellationToken);

    /// <summary>Seeds records below the read-only Entity policy.</summary>
    private static Task<TEntity> Seed<TEntity>(IntegrationHost host, TEntity entity, CancellationToken ct)
        where TEntity : class, IEntity<string>
    {
        var binding = host.Services.GetRequiredService<SourceBindings>().For(typeof(TEntity));
        var operation = DataOperationContext.Capture(DataScopeBinding.Empty, "seed read-only child", binding.Variants, null, ct);
        return binding.Path<TEntity, string>().Upsert(operation, StoreCall.None, entity, ct);
    }

    private static Task<IntegrationHost> StartInMemory()
        => KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "inmemory")
            .WithSetting($"Koan:Data:Sources:{LockedSource}:Adapter", "inmemory")
            .WithSetting($"Koan:Data:Sources:{LockedSource}:Access", "ReadOnly")
            .ConfigureServices(services => services.AddKoan())
            .Start(TestContext.Current.CancellationToken);

    private sealed class CascadeParent : Entity
    {
        public string Name { get; set; } = "";
    }

    [Storage(ReadOnly = true)]
    private sealed class LockedCascadeChild : Entity
    {
        [Parent<CascadeParent>(OnDelete = DeleteBehavior.Cascade)]
        public string ParentId { get; set; } = "";
    }

    private sealed class NullingParent : Entity
    {
        public string Name { get; set; } = "";
    }

    [Storage(ReadOnly = true)]
    private sealed class LockedNulledChild : Entity
    {
        [Parent<NullingParent>(OnDelete = DeleteBehavior.SetNull)]
        public string? ParentId { get; set; }
    }

    private sealed class OpenParent : Entity
    {
        public string Name { get; set; } = "";
    }

    private sealed class OpenCascadeChild : Entity
    {
        [Parent<OpenParent>(OnDelete = DeleteBehavior.Cascade)]
        public string ParentId { get; set; } = "";
    }

    [DataSource(LockedSource)]
    private sealed class CeilingParent : Entity
    {
        public string Name { get; set; } = "";
    }

    [Storage(ReadOnly = true)]
    private sealed class CeilingChild : Entity
    {
        [Parent<CeilingParent>(OnDelete = DeleteBehavior.Cascade)]
        public string ParentId { get; set; } = "";
    }

    private sealed class CeilingChildParent : Entity
    {
        public string Name { get; set; } = "";
    }

    [DataSource(LockedSource)]
    private sealed class CeilingSourcedChild : Entity
    {
        [Parent<CeilingChildParent>(OnDelete = DeleteBehavior.Cascade)]
        public string ParentId { get; set; } = "";
    }

    [Storage(ReadOnly = true)]
    private sealed class LockedParent : Entity
    {
        public string Name { get; set; } = "";
    }

    [Storage(ReadOnly = true)]
    private sealed class LockedParentChild : Entity
    {
        [Parent<LockedParent>(OnDelete = DeleteBehavior.Cascade)]
        public string ParentId { get; set; } = "";
    }
}
