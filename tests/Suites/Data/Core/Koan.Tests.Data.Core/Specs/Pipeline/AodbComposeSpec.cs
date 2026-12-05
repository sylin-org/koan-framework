using System;
using AwesomeAssertions;
using Koan.Core.Capabilities;
using Koan.Core.Composition;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core.Pipeline;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Pipeline;

/// <summary>
/// ARCH-0102 — <see cref="ReadScopeFold.Compose"/> tags each contributor's predicate with the
/// <see cref="FieldProvenance"/> of the managed field(s) it references (the relocated vector store-aware-push logic).
/// A predicate over no managed field is enforceable on a write-stamp-only store (<c>CombineWriteStamped</c>); a
/// predicate over an operation-sourced managed field (soft-delete) is excluded there but kept by the primary-store
/// <c>CombineAll</c>. A Logical scope dimension's equality is not a contributor: the operation's binding carries it. This is the ONE composer the facade, the diagnostic, and the vector path share.
/// </summary>
public sealed class AodbComposeSpec : IDisposable
{
    private readonly IDisposable _composition;

    public AodbComposeSpec() => _composition = KoanCompositionScope.Enter(new ServiceCollection());
    public void Dispose() => _composition.Dispose();

    public sealed class Doc : Koan.Data.Core.Model.Entity { }

    private static ReadScopeInput Input => ReadScopeInput.Now(typeof(Doc));

    // A fake equality over a plain (non-managed) field: what a write-stamp-only store can keep current.
    private sealed class OwnerEquality : IReadFilterContributor
    {
        public Filter? ReadFilter(ReadScopeInput input) => input.Entity.EntityType == typeof(Doc) ? Filter.Eq("__owner", "acme") : null;
        public DataIsolationRequirement RequiredIsolation => DataIsolationRequirement.RowScoped;
    }

    // A fake non-equality contributor over an operation-sourced field (the soft-delete shape).
    private sealed class HideDeleted : IReadFilterContributor
    {
        public Filter? ReadFilter(Koan.Data.Core.Pipeline.ReadScopeInput input) => input.Entity.EntityType == typeof(Doc)
            ? Filter.On(FieldPath.Of("__del"), FilterOperator.Ne, FilterValue.Of(true)) : null;
        public DataIsolationRequirement RequiredIsolation => DataIsolationRequirement.RowScoped;
        public bool ExcludesFromCache(Type t) => t == typeof(Doc);
    }

    [Fact]
    public void Off_composes_to_empty()
        => ReadScopeFold.Compose(Array.Empty<IReadFilterContributor>(), Input).IsEmpty.Should().BeTrue();

    [Fact]
    public void A_predicate_over_no_managed_field_is_enforceable_on_a_write_stamp_only_store()
    {
        var aodb = ReadScopeFold.Compose(new IReadFilterContributor[] { new OwnerEquality() }, Input);

        aodb.Elements.Should().ContainSingle();
        aodb.Elements[0].Provenance.Should().Be(FieldProvenance.AmbientStamped);
        aodb.CombineWriteStamped().Should().NotBeNull();   // a write-stamp-only store CAN keep an ambient field current
        aodb.CombineAll().Should().NotBeNull();
        aodb.Cacheable.Should().BeTrue();
    }

    [Fact]
    public void An_operation_sourced_predicate_is_excluded_from_a_write_stamp_only_store()
    {
        ManagedFieldRegistry.Register(new ManagedFieldDescriptor("__del", typeof(bool), t => t == typeof(Doc)));
        var aodb = ReadScopeFold.Compose(new IReadFilterContributor[] { new HideDeleted() }, Input);

        aodb.Elements.Should().ContainSingle();
        aodb.Elements[0].Provenance.Should().Be(FieldProvenance.OperationSourced);
        aodb.CombineWriteStamped().Should().BeNull();      // the secondary store can't keep it current ⇒ excluded
        aodb.CombineAll().Should().NotBeNull();            // the primary store still applies it
        aodb.Cacheable.Should().BeFalse();                 // a non-equality contributor excludes its entity from cache
    }

    [Fact]
    public void Plain_and_operation_sourced_compose_store_aware()
    {
        ManagedFieldRegistry.Register(new ManagedFieldDescriptor("__del", typeof(bool), t => t == typeof(Doc)));
        var aodb = ReadScopeFold.Compose(
            new IReadFilterContributor[] { new OwnerEquality(), new HideDeleted() }, Input);

        aodb.Elements.Should().HaveCount(2);
        aodb.CombineWriteStamped().Should().BeOfType<FieldFilter>();   // ONLY the owner Eq (the vector push)
        aodb.CombineAll().Should().BeOfType<AllOf>();                  // owner Eq AND hide-deleted (the data push)
    }
}
