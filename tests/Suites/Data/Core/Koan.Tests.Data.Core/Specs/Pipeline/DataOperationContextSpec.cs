using System.Collections.Immutable;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Scope;
using Koan.Core.Semantics.Contributions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Scope;
using Koan.Tests.Data.Core.Support;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Pipeline;

/// <summary>
/// Data 3 (D4a): one data operation captures its inputs once, at its entry. Each scope dimension is read once per
/// operation; the storage name the store asks for reads none, since it is issued from the bound container particles; and
/// what the operation captured does not move when the ambient changes after its entry.
/// </summary>
[Collection(nameof(DataOperationContextSpec))]
[CollectionDefinition(nameof(DataOperationContextSpec), DisableParallelization = true)]
public sealed class DataOperationContextSpec
{
    [DataAdapter("inmemory")]
    public sealed class Ledger : Entity
    {
        public string Note { get; set; } = "";
    }

    [Fact]
    public async Task One_operation_reads_each_dimension_once_and_its_storage_name_reads_none()
    {
        OperationScopeProbe.Declared.Value = true;
        await using var fixture = await DataCoreRuntimeFixture.Create();
        using var scope = OperationScopeProbe.Use(tenant: "t1", shard: "s1");

        var saved = await new Ledger { Note = "first" }.Save();
        OperationScopeProbe.Reads.Should().Be(new DimensionReads(1, 1), "a save binds each dimension once at its entry");

        OperationScopeProbe.Reset();
        var read = await Ledger.Get(saved.Id);
        read!.Note.Should().Be("first");
        OperationScopeProbe.Reads.Should().Be(new DimensionReads(1, 1), "a read binds each dimension once at its entry");
    }

    [Fact]
    public void A_captured_operation_keeps_its_inputs_when_the_ambient_changes_after_entry()
    {
        var builder = new ScopePlanBuilder();
        builder.Add("spec", "tenant", () => ScopeValue.For(Tenant.Value ?? "none"), null, "set a tenant", IsolationGrade.Logical, 0, isOptional: false);
        builder.Add("spec", "shard", () => ScopeValue.For(Shard.Value ?? "none"), null, null, IsolationGrade.Container, 100, isOptional: true);
        var subject = new DataSubjectScope(builder.Build().Untyped, allowHost: true);

        Tenant.Value = "t1";
        Shard.Value = "s1";
        DataOperationContext context;
        using (EntityContext.Partition("p1"))
            context = DataOperationContext.Capture(subject, "spec write", schemaOnly: false, variants: null, hostClock: null, default);

        Tenant.Value = "t2";
        Shard.Value = "s2";
        using (EntityContext.Partition("p2"))
        {
            context.Partition.Should().Be("p1");
            context.Values.Should().ContainSingle().Which.Value.Should().Be("t1");
            context.ContainerParticles.Should().Equal(ImmutableArray.Create(("shard", "s1")));
        }
    }

    [Fact]
    public void A_schema_operation_binds_no_shared_row_dimension_but_still_binds_its_container()
    {
        var builder = new ScopePlanBuilder();
        builder.Add("spec", "tenant", () => ScopeValue.Missing, null, "set a tenant", IsolationGrade.Logical, 0, isOptional: false);
        var rowOnly = new DataSubjectScope(builder.Build().Untyped, allowHost: true);

        DataOperationContext.Capture(rowOnly, "spec ensure ready", schemaOnly: true, variants: null, hostClock: null, default)
            .IsEmpty.Should().BeTrue("a table is made with no tenant in scope");
        FluentActions.Invoking(() => DataOperationContext.Capture(rowOnly, "spec write", schemaOnly: false, variants: null, hostClock: null, default))
            .Should().Throw<ScopeRequiredException>();
    }

    private static readonly AsyncLocal<string?> Tenant = new();
    private static readonly AsyncLocal<string?> Shard = new();
}

public readonly record struct DimensionReads(int Tenant, int Shard);

/// <summary>The spec's two dimensions, counted: a logical tenant and a container shard on <see cref="DataOperationContextSpec.Ledger"/> only.</summary>
public static class OperationScopeProbe
{
    private static readonly AsyncLocal<(string Tenant, string Shard)?> Current = new();

    /// <summary>
    /// Set by the spec before it composes its host: a dimension is host-wide (untyped surfaces bind it too), so only
    /// the spec's own host declares these.
    /// </summary>
    public static readonly AsyncLocal<bool> Declared = new();
    private static int _tenantReads;
    private static int _shardReads;

    public static DimensionReads Reads => new(Volatile.Read(ref _tenantReads), Volatile.Read(ref _shardReads));

    public static void Reset()
    {
        Interlocked.Exchange(ref _tenantReads, 0);
        Interlocked.Exchange(ref _shardReads, 0);
    }

    public static IDisposable Use(string tenant, string shard)
    {
        Reset();
        Current.Value = (tenant, shard);
        return new Pop();
    }

    internal static ScopeValue ReadTenant()
    {
        if (Current.Value is not { } value) return ScopeValue.Host;
        Interlocked.Increment(ref _tenantReads);
        return ScopeValue.For(value.Tenant);
    }

    internal static ScopeValue ReadShard()
    {
        if (Current.Value is not { } value) return ScopeValue.Missing;
        Interlocked.Increment(ref _shardReads);
        return ScopeValue.For(value.Shard);
    }

    private sealed class Pop : IDisposable
    {
        public void Dispose() => Current.Value = null;
    }
}

public sealed class OperationScopeProbeModule : KoanModule, IContributeTo<ScopeContributionTarget>
{
    public void Contribute(ScopeContributionTarget target)
    {
        if (!OperationScopeProbe.Declared.Value) return;
        target.Require(
            "spec-ledger-tenant",
            OperationScopeProbe.ReadTenant,
            static type => type == typeof(DataOperationContextSpec.Ledger),
            "Use OperationScopeProbe.Use in the spec.");
        target.Optional(
            "spec-ledger-shard",
            OperationScopeProbe.ReadShard,
            static type => type == typeof(DataOperationContextSpec.Ledger),
            IsolationGrade.Container);
    }
}
