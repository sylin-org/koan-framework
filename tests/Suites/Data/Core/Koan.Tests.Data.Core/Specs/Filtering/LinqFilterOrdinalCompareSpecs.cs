using System.Linq.Expressions;
using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Filtering.Tests.Specs;

/// <summary>
/// Dogfood #20: ordinal string comparisons written as `string.CompareOrdinal(x.F, c) op 0`,
/// `string.Compare(x.F, c, StringComparison.Ordinal) op 0` or `x.F.CompareTo(c) op 0` lower to the same
/// range FieldFilter as `x.F op c` (pushable to every adapter) instead of an in-memory ClrFilter.
/// </summary>
public sealed class LinqFilterOrdinalCompareSpecs
{
    private static readonly Gamer[] Seed =
    {
        new() { Id = "g1", Name = "Leo" },
        new() { Id = "g2", Name = "Lena" },
        new() { Id = "g3", Name = "Max" },
        new() { Id = "g4", Name = "Mia" },
    };

    private static void Lowers(Expression<Func<Gamer, bool>> predicate, FilterOperator expected, string value)
    {
        var field = LinqFilterCompiler.Compile(predicate).Should().BeOfType<FieldFilter>().Subject;
        field.Field.ToString().Should().Be(nameof(Gamer.Id));
        field.Operator.Should().Be(expected);
        field.Value.Should().BeOfType<FilterValue.Scalar>().Which.Value.Should().Be(value);
        field.IgnoreCase.Should().BeFalse();
    }

    private static void StaysClr(Expression<Func<Gamer, bool>> predicate)
        => LinqFilterCompiler.Compile(predicate).Should().BeOfType<ClrFilter>();

    [Fact]
    public void CompareOrdinal_member_first_lowers_to_Gte_not_ClrFilter()
        => Lowers(g => string.CompareOrdinal(g.Id, "a.") >= 0, FilterOperator.Gte, "a.");

    [Fact]
    public void CompareOrdinal_member_first_maps_every_operator()
    {
        Lowers(g => string.CompareOrdinal(g.Id, "m") > 0, FilterOperator.Gt, "m");
        Lowers(g => string.CompareOrdinal(g.Id, "m") >= 0, FilterOperator.Gte, "m");
        Lowers(g => string.CompareOrdinal(g.Id, "m") < 0, FilterOperator.Lt, "m");
        Lowers(g => string.CompareOrdinal(g.Id, "m") <= 0, FilterOperator.Lte, "m");
        Lowers(g => string.CompareOrdinal(g.Id, "m") == 0, FilterOperator.Eq, "m");
        Lowers(g => string.CompareOrdinal(g.Id, "m") != 0, FilterOperator.Ne, "m");
    }

    [Fact]
    public void Zero_on_the_left_flips_the_operator()
    {
        Lowers(g => 0 < string.CompareOrdinal(g.Id, "m"), FilterOperator.Gt, "m");
        Lowers(g => 0 <= string.CompareOrdinal(g.Id, "m"), FilterOperator.Gte, "m");
        Lowers(g => 0 > string.CompareOrdinal(g.Id, "m"), FilterOperator.Lt, "m");
        Lowers(g => 0 >= string.CompareOrdinal(g.Id, "m"), FilterOperator.Lte, "m");
        Lowers(g => 0 == string.CompareOrdinal(g.Id, "m"), FilterOperator.Eq, "m");
        Lowers(g => 0 != string.CompareOrdinal(g.Id, "m"), FilterOperator.Ne, "m");
    }

    [Fact]
    public void Constant_first_operand_flips_the_operator()
    {
        Lowers(g => string.CompareOrdinal("m", g.Id) > 0, FilterOperator.Lt, "m");
        Lowers(g => string.CompareOrdinal("m", g.Id) >= 0, FilterOperator.Lte, "m");
        Lowers(g => string.CompareOrdinal("m", g.Id) < 0, FilterOperator.Gt, "m");
        Lowers(g => string.CompareOrdinal("m", g.Id) <= 0, FilterOperator.Gte, "m");
        Lowers(g => string.CompareOrdinal("m", g.Id) == 0, FilterOperator.Eq, "m");
        Lowers(g => string.CompareOrdinal("m", g.Id) != 0, FilterOperator.Ne, "m");

        // Both flips compose: 0 > CompareOrdinal(c, x) means c < x, i.e. x > c.
        Lowers(g => 0 > string.CompareOrdinal("m", g.Id), FilterOperator.Gt, "m");
    }

    [Fact]
    public void Ordinal_Compare_and_CompareTo_lower_like_CompareOrdinal()
    {
        Lowers(g => string.Compare(g.Id, "m", StringComparison.Ordinal) >= 0, FilterOperator.Gte, "m");
        Lowers(g => string.Compare("m", g.Id, StringComparison.Ordinal) > 0, FilterOperator.Lt, "m");
        Lowers(g => g.Id.CompareTo("m") < 0, FilterOperator.Lt, "m");
        Lowers(g => 0 <= g.Id.CompareTo("m"), FilterOperator.Gte, "m");
    }

    [Fact]
    public void Captured_bound_is_evaluated_as_the_comparand()
    {
        var lower = "g2";
        Lowers(g => string.CompareOrdinal(g.Id, lower) >= 0, FilterOperator.Gte, "g2");
    }

    [Fact]
    public void Non_ordinal_non_zero_and_field_to_field_comparisons_stay_ClrFilter()
    {
        StaysClr(g => string.CompareOrdinal(g.Id, "m") >= 1);
        StaysClr(g => string.Compare(g.Id, "m", StringComparison.OrdinalIgnoreCase) >= 0);
        StaysClr(g => string.Compare(g.Id, "m") >= 0);
        StaysClr(g => string.CompareOrdinal(g.Id, g.Name) >= 0);
        StaysClr(g => g.Id.CompareTo((object)"m") >= 0);
    }

    [Fact]
    public void Lowered_filter_selects_the_same_rows_as_the_original_predicate()
    {
        Expression<Func<Gamer, bool>> predicate = g => string.CompareOrdinal(g.Id, "g2") >= 0 && 0 > g.Id.CompareTo("g4");
        var lowered = LinqFilterCompiler.Compile(predicate);
        lowered.Should().BeOfType<AllOf>();

        var evaluator = InMemoryFilterEvaluator.Compile<Gamer>(lowered);
        Seed.Where(evaluator).Select(static g => g.Id)
            .Should().Equal(Seed.Where(predicate.Compile()).Select(static g => g.Id))
            .And.Equal("g2", "g3");
    }
}
