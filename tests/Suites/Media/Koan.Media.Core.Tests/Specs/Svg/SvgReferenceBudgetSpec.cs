using System.Text;
using Koan.Media.Core.Formats;

namespace Koan.Media.Core.Tests.Specs.Svg;

/// <summary>
/// A document may not multiply itself through <c>use</c> references: instances and chains are bounded before
/// Skia draws anything, and an ordinary reuse of a symbol still passes.
/// </summary>
public sealed class SvgReferenceBudgetSpec
{
    private const string Root = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 100 100\">";

    private static byte[] Bytes(string body) => Encoding.UTF8.GetBytes($"{Root}{body}</svg>");

    private static string Uses(string target, int count) =>
        string.Concat(Enumerable.Repeat($"<use href=\"#{target}\"/>", count));

    [Fact]
    public void A_symbol_reused_a_few_times_passes()
    {
        var body = $"<defs><symbol id=\"s\"><rect width=\"10\" height=\"10\"/></symbol></defs>{Uses("s", 10)}";
        var act = () => SvgValidator.ValidateOrThrow(Bytes(body));
        act.Should().NotThrow();
    }

    [Fact]
    public void Layers_of_uses_that_multiply_pass_the_budget_are_refused()
    {
        // 3 levels of 10 uses each expand to 10 + 100 + 1000 instances.
        var body = "<defs><g id=\"g0\"><rect width=\"1\" height=\"1\"/></g>"
            + $"<g id=\"g1\">{Uses("g0", 10)}</g>"
            + $"<g id=\"g2\">{Uses("g1", 10)}</g></defs>"
            + Uses("g2", 10);
        var act = () => SvgValidator.ValidateOrThrow(Bytes(body));
        act.Should().Throw<SvgValidationException>()
            .Which.Kind.Should().Be(SvgValidationKind.ReferenceBudgetExceeded);
    }

    [Fact]
    public void A_reference_chain_longer_than_the_budget_is_refused()
    {
        var body = "<defs><g id=\"g0\"><rect width=\"1\" height=\"1\"/></g>"
            + "<g id=\"g1\"><use href=\"#g0\"/></g>"
            + "<g id=\"g2\"><use href=\"#g1\"/></g>"
            + "<g id=\"g3\"><use href=\"#g2\"/></g>"
            + "<g id=\"g4\"><use href=\"#g3\"/></g></defs>"
            + "<use href=\"#g4\"/>";
        var act = () => SvgValidator.ValidateOrThrow(Bytes(body));
        act.Should().Throw<SvgValidationException>()
            .Which.Kind.Should().Be(SvgValidationKind.ReferenceBudgetExceeded);
    }

    [Fact]
    public void A_use_that_references_itself_is_refused()
    {
        var body = "<g id=\"loop\"><use href=\"#loop\"/></g><use href=\"#loop\"/>";
        var act = () => SvgValidator.ValidateOrThrow(Bytes(body));
        act.Should().Throw<SvgValidationException>()
            .Which.Kind.Should().Be(SvgValidationKind.ReferenceBudgetExceeded);
    }

    [Fact]
    public void Many_flat_uses_over_the_instance_budget_are_refused()
    {
        var body = $"<defs><rect id=\"r\" width=\"1\" height=\"1\"/></defs>{Uses("r", SvgValidator.MaxUseInstances + 1)}";
        var act = () => SvgValidator.ValidateOrThrow(Bytes(body));
        act.Should().Throw<SvgValidationException>()
            .Which.Kind.Should().Be(SvgValidationKind.ReferenceBudgetExceeded);
    }
}
