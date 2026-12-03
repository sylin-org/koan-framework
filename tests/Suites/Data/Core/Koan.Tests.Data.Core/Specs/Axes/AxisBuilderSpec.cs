using System;
using AwesomeAssertions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Axes;
using Xunit;

namespace Koan.Data.Axes.Tests;

/// <summary>
/// ARCH-0101 §7/§8 (D1) — the <see cref="Axis"/> builder's argument guards and the per-axis <see cref="Axis.Validate"/>
/// shape rules (fail loud at boot, never ship a half-axis). The builder is purely accumulative; validity is enforced in
/// one place. An ambient value is a scope dimension, so an axis field is set only by its operation. Pins the malformed-declaration set the design review flagged.
/// </summary>
public sealed class AxisBuilderSpec
{
    private sealed class Doc { }

    private static readonly Filter Hide = Filter.Eq("__x", "v");

    // --- verb argument guards ---

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Named_rejects_blank(string id)
        => FluentActions.Invoking(() => new Axis().Named(id)).Should().Throw<ArgumentException>();

    [Fact]
    public void Field_rejects_blank_storage_name()
        => FluentActions.Invoking(() => new Axis().Field("")).Should().Throw<ArgumentException>();

    [Fact]
    public void Reads_rejects_null_predicate()
        => FluentActions.Invoking(() => new Axis().Reads(null!)).Should().Throw<ArgumentNullException>();

    [Fact]
    public void AppliesTo_rejects_null_predicate()
        => FluentActions.Invoking(() => new Axis().AppliesTo(null!)).Should().Throw<ArgumentNullException>();

    // --- Logical helpers ---

    [Fact]
    public void Logical_SetTrue_sets_the_field_to_true()
    {
        var op = Logical.SetTrue("__deleted");
        op.Field.Should().Be("__deleted");
        op.OnDeleteValue.Should().Be(true);
    }

    [Fact]
    public void Logical_Set_sets_an_arbitrary_value()
    {
        var op = Logical.Set("__state", 7);
        op.Field.Should().Be("__state");
        op.OnDeleteValue.Should().Be(7);
    }

    // --- Validate: well-formed axes pass ---

    [Fact]
    public void A_soft_delete_shaped_axis_validates()
        => FluentActions.Invoking(() => new Axis()
            .Named("archived").AppliesTo(t => t == typeof(Doc))
            .Field("__archived", typeof(bool))
            .Reads(_ => Hide)
            .OnDelete(Logical.SetTrue("__archived"))
            .Validate()).Should().NotThrow();

    [Fact]
    public void A_predicate_only_axis_validates()
        => FluentActions.Invoking(() => new Axis()
            .Named("moderation").Reads(_ => Hide)
            .Validate()).Should().NotThrow();

    // --- Validate: malformed axes fail loud ---

    [Fact]
    public void An_unnamed_axis_is_rejected()
        => FluentActions.Invoking(() => new Axis().Reads(_ => Hide).Validate())
            .Should().Throw<InvalidOperationException>().WithMessage("*Named*");

    [Fact]
    public void An_empty_axis_with_no_plane_is_rejected()
        => FluentActions.Invoking(() => new Axis().Named("empty").Validate())
            .Should().Throw<InvalidOperationException>().WithMessage("*no plane*");

    [Fact]
    public void A_field_no_operation_sets_is_rejected_as_an_ambient_value()
        => FluentActions.Invoking(() => new Axis()
            .Named("tenant").Field("__koan_tenant")
            .Validate()).Should().Throw<InvalidOperationException>().WithMessage("*scope dimension*");

    [Fact]
    public void OnDelete_without_a_matching_field_is_rejected()
        => FluentActions.Invoking(() => new Axis()
            .Named("archived").Field("__archived", typeof(bool))
            .OnDelete(Logical.SetTrue("__different"))
            .Validate()).Should().Throw<InvalidOperationException>().WithMessage("*matching .Field*");

    [Fact]
    public void OnDelete_with_no_field_at_all_is_rejected()
        => FluentActions.Invoking(() => new Axis()
            .Named("archived").Reads(_ => Hide).OnDelete(Logical.SetTrue("__archived"))
            .Validate()).Should().Throw<InvalidOperationException>();

    [Fact]
    public void OnDelete_value_type_must_match_the_field_clr_type()
        => FluentActions.Invoking(() => new Axis()
            .Named("archived").Field("__archived", typeof(bool))
            .OnDelete(Logical.Set("__archived", "nope"))   // a string value into a bool field
            .Validate()).Should().Throw<InvalidOperationException>().WithMessage("*assignable to the field's CLR type*");

    [Fact]
    public void OnDelete_with_a_null_value_is_allowed_regardless_of_field_type()
        => FluentActions.Invoking(() => new Axis()
            .Named("archived").Field("__archived", typeof(bool))
            .OnDelete(Logical.Set("__archived", null))     // null = clear the field; type-check skipped
            .Validate()).Should().NotThrow();
}
