using AwesomeAssertions;
using Koan.Core.Scope;
using Koan.Core.Semantics;
using Xunit;

namespace Koan.Core.Tests.Semantics;

public sealed class ScopePlanSpec
{
    private sealed class TenantEntity;
    private sealed class HostEntity;

    [Fact]
    public void Empty_builder_publishes_the_shared_empty_plan()
    {
        var plan = new ScopePlanBuilder().Build();

        plan.Should().BeSameAs(ScopePlan.Empty);
        plan.Untyped.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void Dimension_order_is_canonical_by_order_then_id_and_independent_of_contribution_order()
    {
        var forward = Build(("region", "module-b", 0), ("tenant", "module-a", 0));
        var reverse = Build(("tenant", "module-a", 0), ("region", "module-b", 0));

        forward.Dimensions.Select(static dimension => dimension.Id)
            .Should().Equal("region", "tenant");
        reverse.Dimensions.Select(static dimension => dimension.Id)
            .Should().Equal("region", "tenant");

        var ordered = Build(("zeta", "module-a", 10), ("alpha", "module-b", 20), ("beta", "module-c", 5));
        ordered.Dimensions.Select(static dimension => dimension.Id)
            .Should().Equal("beta", "zeta", "alpha");
    }

    [Fact]
    public void Duplicate_dimension_rejects_before_a_plan_is_published()
    {
        var builder = new ScopePlanBuilder();
        Add(builder, "module-a", "tenant", () => ScopeValue.For("a"));
        Add(builder, "module-b", "TENANT", () => ScopeValue.For("b"));

        var build = builder.Build;

        build.Should().Throw<InvalidOperationException>()
            .WithMessage("*dimension 'tenant'*module-a, module-b*One capability must own*");
    }

    [Fact]
    public void Structural_compilation_never_reads_the_ambient_value()
    {
        var reads = 0;
        var builder = new ScopePlanBuilder();
        Add(builder, "module-a", "tenant", () =>
        {
            reads++;
            return ScopeValue.For("secret-tenant");
        });

        var scope = builder.Build().For(typeof(TenantEntity));

        reads.Should().Be(0);
        scope.DimensionIds.Should().Equal("tenant");

        scope.Bind("entity read").Should().ContainSingle()
            .Which.Value.Should().Be("secret-tenant");
        reads.Should().Be(1);
    }

    [Fact]
    public void Concrete_host_and_missing_states_remain_distinct()
    {
        var current = ScopeValue.For("tenant-a");
        var builder = new ScopePlanBuilder();
        Add(builder, "module-a", "tenant", () => current);
        var scope = builder.Build().Untyped;

        scope.Bind("cache read").Should().ContainSingle()
            .Which.Should().Be(new ScopeBinding("tenant", "tenant-a", IsolationGrade.Logical));

        current = ScopeValue.Host;
        scope.Bind("cache read").Should().BeEmpty();

        current = ScopeValue.Missing;
        var bind = () => scope.Bind("cache read");
        bind.Should().Throw<ScopeRequiredException>()
            .WithMessage("Scope dimension 'tenant' is required for 'cache read'. Establish context before continuing.");
    }

    [Fact]
    public void Type_applicability_is_compiled_once_without_affecting_untyped_operations()
    {
        var checks = 0;
        var builder = new ScopePlanBuilder();
        Add(
            builder,
            "module-a",
            "tenant",
            () => ScopeValue.For("a"),
            type =>
            {
                checks++;
                return type != typeof(HostEntity);
            });
        var plan = builder.Build();

        plan.For(typeof(TenantEntity)).IsEmpty.Should().BeFalse();
        plan.For(typeof(TenantEntity)).IsEmpty.Should().BeFalse();
        plan.For(typeof(HostEntity)).IsEmpty.Should().BeTrue();
        plan.Untyped.IsEmpty.Should().BeFalse();
        checks.Should().Be(2);
    }

    [Fact]
    public void Independent_hosts_do_not_share_dimensions_or_scope_memos()
    {
        var first = Build(("tenant", "module-a", 0));
        var second = Build(("region", "module-b", 0));

        first.For(typeof(TenantEntity)).DimensionIds.Should().Equal("tenant");
        second.For(typeof(TenantEntity)).DimensionIds.Should().Equal("region");
    }

    [Fact]
    public void Runtime_value_string_representation_is_redacted()
    {
        ScopeValue.For("do-not-report").ToString().Should().Be("Concrete(<redacted>)");
    }

    [Fact]
    public void Isolation_grades_and_order_are_preserved_in_bindings()
    {
        var builder = new ScopePlanBuilder();
        builder.ForOwner(new SemanticId("module-logical")).Require(
            "tenant",
            () => ScopeValue.For("t1"),
            appliesTo: null,
            "Establish tenant.",
            IsolationGrade.Logical,
            order: 20);
        builder.ForOwner(new SemanticId("module-container")).Require(
            "partition",
            () => ScopeValue.For("p1"),
            appliesTo: null,
            "Establish partition.",
            IsolationGrade.Container,
            order: 10);
        builder.ForOwner(new SemanticId("module-physical")).Require(
            "shard",
            () => ScopeValue.For("s1"),
            appliesTo: null,
            "Establish shard.",
            IsolationGrade.Physical,
            order: 30);

        var bindings = builder.Build().For(typeof(TenantEntity)).Bind("entity write");

        bindings.Should().Equal(
            new ScopeBinding("partition", "p1", IsolationGrade.Container),
            new ScopeBinding("tenant", "t1", IsolationGrade.Logical),
            new ScopeBinding("shard", "s1", IsolationGrade.Physical));
    }

    [Fact]
    public void Optional_dimension_skips_missing_and_host_and_emits_when_concrete()
    {
        var current = ScopeValue.Missing;
        var builder = new ScopePlanBuilder();
        builder.ForOwner(new SemanticId("module-opt")).Optional(
            "environment",
            () => current,
            appliesTo: null,
            IsolationGrade.Container,
            order: 100);

        var scope = builder.Build().For(typeof(TenantEntity));

        scope.Bind("entity read").Should().BeEmpty();

        current = ScopeValue.Host;
        scope.Bind("entity read").Should().BeEmpty();

        current = ScopeValue.For("blue");
        scope.Bind("entity read").Should().ContainSingle()
            .Which.Should().Be(new ScopeBinding("environment", "blue", IsolationGrade.Container));
    }

    [Fact]
    public void Multiple_physical_bindings_in_one_operation_fail_loudly()
    {
        var builder = new ScopePlanBuilder();
        builder.ForOwner(new SemanticId("module-a")).Require(
            "shard-a",
            () => ScopeValue.For("db-1"),
            appliesTo: null,
            "Establish shard A.",
            IsolationGrade.Physical,
            order: 1);
        builder.ForOwner(new SemanticId("module-b")).Require(
            "shard-b",
            () => ScopeValue.For("db-2"),
            appliesTo: null,
            "Establish shard B.",
            IsolationGrade.Physical,
            order: 2);

        var scope = builder.Build().For(typeof(TenantEntity));
        var bind = () => scope.Bind("entity read");

        bind.Should().Throw<InvalidOperationException>()
            .WithMessage("*at most one ambient Physical scope dimension*");
    }

    private static ScopePlan Build(params (string Id, string Owner, int Order)[] dimensions)
    {
        var builder = new ScopePlanBuilder();
        foreach (var (id, owner, order) in dimensions)
            Add(builder, owner, id, () => ScopeValue.For($"{id}-value"), order: order);
        return builder.Build();
    }

    private static void Add(
        ScopePlanBuilder builder,
        string owner,
        string id,
        Func<ScopeValue> read,
        Func<Type, bool>? appliesTo = null,
        IsolationGrade grade = IsolationGrade.Logical,
        int order = 0) =>
        builder.ForOwner(new SemanticId(owner)).Require(
            id,
            read,
            appliesTo,
            "Establish context before continuing.",
            grade,
            order);
}
