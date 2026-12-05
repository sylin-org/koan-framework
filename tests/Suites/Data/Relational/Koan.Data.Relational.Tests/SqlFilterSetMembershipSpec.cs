using AwesomeAssertions;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core.Filtering;
using Koan.Data.Relational;
using Koan.Data.Relational.Linq;
using Koan.Data.Relational.Mapping;
using Xunit;

namespace Koan.Data.Relational.Tests;

/// <summary>
/// DATA-0162: a set binds as one value where the dialect carries one, else one parameter per member in IN lists the
/// dialect allows; and a <c>Not</c> over a field's <c>In</c> lowers as its <c>Nin</c>, the exact complement under the
/// null rules <see cref="SqlFilterNullSemanticsSpec"/> pins.
/// </summary>
public sealed class SqlFilterSetMembershipSpec
{
    private static (string Sql, IReadOnlyList<object?> Parameters) Translate(Filter filter, IRelationalDialect dialect)
    {
        var plan = RelationalManagedMapping.Compile<Scored>("Default", StorageAddress.From("SCORED"));
        var spelling = new SqlFilterSpelling(dialect, plan);
        var walked = FilterWalker.Walk(filter, spelling, typeof(Scored));
        walked.Residual.Should().BeNull();
        spelling.VerifyParameterLimit();
        var sql = walked.MatchesAll ? "1=1" : walked.MatchesNone ? "1=0" : walked.Node.Sql;
        return (sql, spelling.Parameters);
    }

    private static Filter In(params object?[] members) => Filter.On(FieldPath.Of("Score"), FilterOperator.In, FilterValue.Many(members));

    [Fact]
    public void A_dialect_that_carries_the_set_binds_it_as_one_value()
    {
        var (sql, parameters) = Translate(In(1, 2, 3), new SetDialect());
        sql.Should().Be("(read(Score) = ANY(@p0))");
        parameters.Should().ContainSingle().Which.Should().BeEquivalentTo(new object[] { 1, 2, 3 });
    }

    [Fact]
    public void A_null_member_stays_outside_the_bound_set()
    {
        var (sql, parameters) = Translate(In(null, 1), new SetDialect());
        sql.Should().Be("((read(Score) = ANY(@p0)) OR (read(Score) IS NULL))");
        parameters.Should().ContainSingle();
    }

    [Fact]
    public void A_statement_past_the_parameters_with_no_set_that_can_move_is_refused_by_name()
    {
        var translate = () => Translate(In(1, 2, 3, 4), new BoundedDialect());
        translate.Should().Throw<NotSupportedException>()
            .WithMessage("*binds 4 parameters, more than the 3*4 Int32*");
        Translate(In(1, 2, 3), new BoundedDialect()).Parameters.Should().HaveCount(3);
    }

    [Fact]
    public void A_collection_list_binds_as_one_value_wherever_the_dialect_carries_it()
    {
        var (sql, parameters) = Translate(
            Filter.HasAny("Tags", new object?[] { "a", "b", "c" }), new SetDialect());
        sql.Should().Be("any(read(Tags), @p0)");
        parameters.Should().ContainSingle();
    }

    [Fact]
    public void A_statement_of_plain_comparisons_past_the_bound_says_so()
    {
        var filter = Filter.All(
            Filter.Eq("Score", 1), Filter.Eq("Level", 2), Filter.Eq("Score", 3), Filter.Eq("Level", 4));
        var translate = () => Translate(filter, new BoundedDialect());
        translate.Should().Throw<NotSupportedException>().WithMessage("*binds 4 parameters*plain comparisons*");
    }

    [Fact]
    public void Not_over_in_lowers_as_nin()
        => Translate(new Not(In(1, 2)), new PlainDialect()).Sql
            .Should().Be(Translate(Filter.On(FieldPath.Of("Score"), FilterOperator.Nin, FilterValue.Many(new object?[] { 1, 2 })), new PlainDialect()).Sql);

    [Fact]
    public void Not_over_nin_lowers_as_in()
        => Translate(new Not(Filter.On(FieldPath.Of("Score"), FilterOperator.Nin, FilterValue.Many(new object?[] { null, 1 }))), new PlainDialect()).Sql
            .Should().Be("((read(Score) IN (@p0)) OR (read(Score) IS NULL))");

    public sealed class Scored : IEntity<string>
    {
        public string Id { get; set; } = "";
        public int? Score { get; set; }
        public int Level { get; set; }
        public List<string> Tags { get; set; } = [];
    }

    private class PlainDialect : TestJsonRelationalDialect
    {
        public override string Read(PhysicalPath path, MappingValueShape shape, Type physicalType, string? rowQualifier = null) =>
            $"read({path.Segments.Last()})";
    }

    private sealed class BoundedDialect() : TestJsonRelationalDialect(store: new StoreProfile(maxParameters: 3))
    {
        public override string Read(PhysicalPath path, MappingValueShape shape, Type physicalType, string? rowQualifier = null) =>
            $"read({path.Segments.Last()})";
    }

    private sealed class SetDialect : PlainDialect, IRelationalSetParameter
    {
        public bool CanBind(Type elementType) => true;

        public string? MemberOf(SqlOperand column, IReadOnlyList<object?> members, bool negate, Func<object?, string> bind)
            => $"{column.Sql} {(negate ? "<> ALL" : "= ANY")}({bind(members.ToArray())})";

        public string? CollectionMemberOf(SqlOperand column, IReadOnlyList<object?> members, SetMatch match, Type elementType,
            Func<object?, string> bind)
            => match == SetMatch.Any ? $"any({column.Sql}, {bind(members.ToArray())})" : null;
    }
}
