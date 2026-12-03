using Koan.Core.Naming;

namespace Koan.Tests.Core.Unit.Specs.Naming;

public sealed class NameCasingSpec
{
    [Theory]
    [InlineData(NameCasing.AsIs, "OrderLine")]
    [InlineData(NameCasing.Lower, "orderline")]
    [InlineData(NameCasing.Upper, "ORDERLINE")]
    [InlineData(NameCasing.Snake, "order_line")]
    [InlineData(NameCasing.Kebab, "order-line")]
    [InlineData(NameCasing.Pascal, "OrderLine")]
    [InlineData(NameCasing.Camel, "orderLine")]
    public void Each_rule_cases_a_name_its_own_way(NameCasing casing, string expected)
        => casing.Apply("OrderLine").Should().Be(expected);

    [Fact]
    public void Words_split_at_separators_and_upper_case_letters()
        => NameCasing.Snake.Apply("order-line item_Name").Should().Be("order_line_item_name");

    [Fact]
    public void An_unbounded_grammar_keeps_names_as_they_are()
    {
        NameGrammar.Unbounded.MaxBytes.Should().BeNull();
        NameGrammar.Unbounded.Casing.Should().Be(NameCasing.AsIs);
    }
}
