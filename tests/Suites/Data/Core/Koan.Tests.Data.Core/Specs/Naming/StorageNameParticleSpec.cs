using Koan.Data.Core.Naming;
using System;
using System.Threading;
using AwesomeAssertions;
using Koan.Core.Composition;
using Koan.Core.Naming;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core.Model;
using Koan.Tests.Data.Core.Support;
using Xunit;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Naming;

/// <summary>
/// ARCH-0101 §3 — the container-name particle plane. A Container-grade scope dimension (tenancy) folds a LEADING
/// particle around the anchor (<c>T1-base</c>),
/// the partition still TRAILS (<c>#alpha</c>), and "the axis is never in the spine" (the anchor <c>base</c> is
/// untouched). The decisive security pin: the ambient axis value is in the storage variant's key, so two axis values
/// get DISTINCT names — a per-container name can never be held and served across tenants. A non-applicable type stays
/// byte-identical even with the dimension declared.
/// </summary>
public sealed class StorageNameParticleSpec : IDisposable
{
    private static readonly AsyncLocal<string?> _tenant = new();
    private readonly IDisposable _composition;

    public StorageNameParticleSpec() => _composition = KoanCompositionScope.Enter(new ServiceCollection());
    public void Dispose() { _tenant.Value = null; _composition.Dispose(); }

    private static IDisposable Tenant(string id)
    {
        var prev = _tenant.Value;
        _tenant.Value = id;
        return new Pop(() => _tenant.Value = prev);
    }

    private sealed class Pop(Action undo) : IDisposable { public void Dispose() => undo(); }

    public sealed class NamedDoc : Entity { }
    public sealed class OtherDoc : Entity { }

    // The Container-grade tenant dimension: a LEADING particle joined with '-', only for NamedDoc, only when a tenant
    // is in scope (host / no-tenant ⇒ no value ⇒ byte-identical name).
    private static readonly IServiceProvider Tenancy =
        ScopePlans.Optional("tenant", static () => _tenant.Value, static type => type == typeof(NamedDoc));

    private static Func<StorageNamingCapability> Cap() => static () => new StorageNamingCapability { NameOverride = _ => "base" };
    private sealed class Store : INamingProvider
    {
        public string Provider => "name-particle-spec";
        public StorageNamingCapability GetNamingCapability(IServiceProvider services) => Cap()();
    }

    // A case-folding adapter (e.g. Postgres lowercases identifiers) — proves the policy-aware injectivity guard.
    private static StorageNamingCapability LowercaseCap() => new() { NameOverride = _ => "base", Partition = new PartitionTokenPolicy { Lowercase = true } };

    [Fact]
    public void A_leading_axis_particle_wraps_the_anchor_and_the_partition_still_trails()
    {
        using (Tenant("T1"))
            StorageNameGenerator.Compose(typeof(NamedDoc), "alpha", Cap()(), services: Tenancy).Value.Should().Be("T1-base#alpha");
    }

    [Fact]
    public void No_axis_in_scope_is_byte_identical()
    {
        // NamedDoc with no tenant in scope ⇒ no particle ⇒ the bare anchor + partition.
        StorageNameGenerator.Compose(typeof(NamedDoc), "alpha", Cap()(), services: Tenancy).Value.Should().Be("base#alpha");
    }

    [Fact]
    public void A_non_applicable_type_is_byte_identical_even_with_the_dimension_declared()
    {
        using (Tenant("T1"))   // active tenant, but the dimension does not apply to OtherDoc
            StorageNameGenerator.Compose(typeof(OtherDoc), "alpha", Cap()(), services: Tenancy).Value.Should().Be("base#alpha");
    }

    [Fact]
    public void No_dimension_is_byte_identical()
    {
        // No dimension at all — the pre-ARCH-0101 path.
        StorageNameGenerator.Compose(typeof(NamedDoc), "alpha", Cap()()).Value.Should().Be("base#alpha");
    }

    [Fact]
    public void The_axis_value_is_in_the_variant_key_so_two_tenants_get_distinct_names()
    {
        // The decisive security pin: a per-container name (T1-base) must NEVER be held and served to another tenant.
        var variants = new StorageVariants(
            typeof(NamedDoc), new Store(), NameGrammar.Unbounded, source: null, capacity: 8,
            Tenancy);

        string n1, n2, host;
        using (Tenant("T1")) n1 = variants.Variant("alpha").Container.Value;
        using (Tenant("T2")) n2 = variants.Variant("alpha").Container.Value;
        host = variants.Variant("alpha").Container.Value;

        n1.Should().Be("T1-base#alpha");
        n2.Should().Be("T2-base#alpha");   // NOT T1's cached name
        host.Should().Be("base#alpha");    // no tenant ⇒ bare anchor
    }

    [Fact]
    public void A_lossy_axis_value_fails_closed_so_two_scopes_can_never_share_a_container()
    {
        // ARCH-0101 §8 + the adversarial-review finding: 'acme/east' and 'acme_east' both sanitize to 'acme_east' — a
        // silent cross-scope container share. The seam fails closed on the non-injective value (parity with the
        // partition front-door, PartitionNameValidator).
        using (Tenant("acme/east"))
        {
            var act = () => StorageNameGenerator.Compose(typeof(NamedDoc), "alpha", Cap()(), services: Tenancy).Value;
            act.Should().Throw<ArgumentException>().WithMessage("*not identifier-injective*");
        }
        using (Tenant("acme_east"))   // the canonical token is fine
            StorageNameGenerator.Compose(typeof(NamedDoc), "alpha", Cap()(), services: Tenancy).Value.Should().Be("acme_east-base#alpha");
    }

    [Fact]
    public void On_a_case_folding_adapter_a_mixed_case_axis_value_fails_closed()
    {
        // 'Acme' and 'acme' both fold to 'acme' on a Lowercase adapter — the policy-aware guard rejects the non-canonical one.
        using (Tenant("Acme"))
        {
            var act = () => StorageNameGenerator.Compose(typeof(NamedDoc), "alpha", LowercaseCap(), services: Tenancy).Value;
            act.Should().Throw<ArgumentException>().WithMessage("*not identifier-injective*");
        }
        using (Tenant("acme"))   // already lower-case ⇒ canonical ⇒ accepted
            StorageNameGenerator.Compose(typeof(NamedDoc), "alpha", LowercaseCap(), services: Tenancy).Value.Should().Be("acme-base#alpha");
    }
}
