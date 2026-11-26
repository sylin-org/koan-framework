using AwesomeAssertions;
using Koan.Core.Composition;
using Koan.Core.Diagnostics;
using Koan.Core.Infrastructure;
using Koan.Core.Scope;
using Koan.Core.Semantics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Core.Tests.Semantics;

public sealed class ScopeCompositionSpec
{
    [Fact]
    public void Active_plan_projects_stable_coverage_without_ambient_values()
    {
        var plan = Plan("private-tenant-value");
        var services = new ServiceCollection()
            .AddSingleton(plan)
            .AddSingleton<IScopeRealization>(new Receipt(
                new ScopeRealizationDescriptor("storage", "path-prefix", ["list", "typed.key"])))
            .BuildServiceProvider();
        var builder = new KoanCompositionBuilder();

        ScopeCompositionFacts.Project(builder, services);
        builder.ApplyTo(out _, out var capabilities, out _, out _, out var facts);

        capabilities!["scope:dimensions"].Should().Equal("tenant");
        capabilities["scope:storage"].Should().BeEquivalentTo(
            "guarantee.enforced-or-rejected",
            "list",
            "realization.path-prefix",
            "typed.key");
        facts.Should().Contain(fact => fact.Code == Constants.Diagnostics.Codes.ScopeDimensionsActive);
        facts.Should().Contain(fact =>
            fact.Code == Constants.Diagnostics.Codes.ScopeRealizationActive
            && fact.Kind == KoanFactKind.Guarantee);
        KoanFactJson.Serialize(new KoanFactEnvelope(Constants.Diagnostics.FactSchemaVersion, 1, "test", DateTimeOffset.UnixEpoch, true, facts))
            .Should().NotContain("private-tenant-value");
    }

    [Fact]
    public void Empty_plan_emits_no_scope_claims()
    {
        var services = new ServiceCollection()
            .AddSingleton(ScopePlan.Empty)
            .AddSingleton<IScopeRealization>(new Receipt(
                new ScopeRealizationDescriptor("storage", "path-prefix", ["list"])))
            .BuildServiceProvider();
        var builder = new KoanCompositionBuilder();

        ScopeCompositionFacts.Project(builder, services);
        builder.ApplyTo(out _, out var capabilities, out _, out _, out var facts);

        capabilities.Should().BeNull();
        facts.Should().BeEmpty();
    }

    [Fact]
    public void Duplicate_pillar_receipts_reject_instead_of_overstating_a_guarantee()
    {
        var services = new ServiceCollection()
            .AddSingleton(Plan("tenant-a"))
            .AddSingleton<IScopeRealization>(new Receipt(
                new ScopeRealizationDescriptor("cache", "first", ["generic.key"])))
            .AddSingleton<IScopeRealization>(new Receipt(
                new ScopeRealizationDescriptor("cache", "second", ["generic.key"])))
            .BuildServiceProvider();
        var builder = new KoanCompositionBuilder();

        ScopeCompositionFacts.Project(builder, services);
        builder.ApplyTo(out _, out _, out _, out _, out var facts);

        facts.Should().ContainSingle(fact =>
            fact.Code == Constants.Diagnostics.Codes.ScopeRealizationRejected
            && fact.State == KoanFactState.Rejected
            && fact.Subject == "scope:cache");
        facts.Should().NotContain(fact => fact.Code == Constants.Diagnostics.Codes.ScopeRealizationActive);
    }

    [Fact]
    public void Evidence_contract_rejects_prose_and_value_shaped_tokens()
    {
        var act = () => new ScopeRealizationDescriptor(
            "storage",
            "path-prefix",
            ["tenant/acme"]);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void A_declared_participant_without_a_realization_is_rejected_in_facts()
    {
        var services = new ServiceCollection()
            .AddSingleton(Plan("tenant-a"))
            .AddSingleton(new ScopeParticipation("cache", typeof(Receipt), "Register the cache realization."))
            .BuildServiceProvider();
        var builder = new KoanCompositionBuilder();

        ScopeCompositionFacts.Project(builder, services);
        builder.ApplyTo(out _, out _, out _, out _, out var facts);

        facts.Should().ContainSingle(fact =>
            fact.Code == Constants.Diagnostics.Codes.ScopeRealizationRejected
            && fact.Subject == "scope:cache");
    }

    [Fact]
    public void Composition_refuses_an_active_dimension_with_an_unrealized_participant()
    {
        var services = new ServiceCollection();
        ScopeParticipation.Declare(services, new ScopeParticipation("cache", typeof(Receipt), "Register the cache realization."));
        ScopeParticipation.Declare(services, new ScopeParticipation("cache", typeof(Receipt), "duplicate declaration"));

        var verify = () => ScopeParticipation.Verify(services, Plan("tenant-a"));
        var empty = () => ScopeParticipation.Verify(services, ScopePlan.Empty);

        verify.Should().Throw<InvalidOperationException>()
            .WithMessage("*tenant*'cache'*Register the cache realization.*");
        empty.Should().NotThrow();
        services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(ScopeParticipation));

        services.AddSingleton<IScopeRealization, Receipt>();
        verify.Should().NotThrow();
    }

    [Fact]
    public void Service_provider_participation_registration_and_verification_enforce_realization()
    {
        var services = new ServiceCollection();
        ScopeParticipation.Register(services, "storage", "Register the storage realization.");
        using var missingProvider = services.BuildServiceProvider();

        var verifyMissing = () => ScopeParticipation.Verify(missingProvider, Plan("tenant-a"));
        verifyMissing.Should().Throw<InvalidOperationException>()
            .WithMessage("*storage*Register the storage realization.*");

        services.AddSingleton<IScopeRealization>(new Receipt(
            new ScopeRealizationDescriptor("storage", "path-prefix", ["list"])));
        using var realizedProvider = services.BuildServiceProvider();

        var verifyRealized = () => ScopeParticipation.Verify(realizedProvider, Plan("tenant-a"));
        verifyRealized.Should().NotThrow();
    }

    private static ScopePlan Plan(string currentValue)
    {
        var builder = new ScopePlanBuilder();
        builder.ForOwner(new SemanticId("spec.owner")).Require(
            "tenant",
            () => ScopeValue.For(currentValue),
            appliesTo: null,
            "Establish a tenant context.");
        return builder.Build();
    }

    private sealed record Receipt(ScopeRealizationDescriptor ScopeRealization)
        : IScopeRealization;
}
