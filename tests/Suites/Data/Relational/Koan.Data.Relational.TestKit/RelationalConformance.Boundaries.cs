using AwesomeAssertions;
using Koan.Data.AdapterSurface.TestKit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace Koan.Data.Relational.TestKit;

/// <summary>
/// Boundary specs (TEST-0004): a parameter limit is proven at the boundary, not by volume. The limit is the declared one
/// (<c>StoreProfile.MaxParameters</c>) lowered through <c>Koan:Data:Relational:MaxParameters</c>, so a few rows sit
/// past it where the Saturation tier needs tens of thousands (<see cref="DataAdapterSaturation{TFixture}"/>).
/// </summary>
public abstract partial class RelationalConformance<TFixture>
{
    private const int DeclaredLimit = DeclaredBounds.ParameterLimit;
    private const int PastTheLimit = DeclaredBounds.PastTheParameterLimit;

    private static readonly KeyValuePair<string, string?>[] SmallLimit = DeclaredBounds.SmallLimit;

    [Fact(DisplayName = "DATA-0162/boundary: a read and a remove past the declared parameter limit work, without and with a read scope")]
    public async Task IdentitySets_past_a_declared_parameter_limit_are_read_and_removed()
    {
        RequireBackingStore();
        await using var host = await Boot(SmallLimit, LargeIdentitySets.Declare);
        host.Services.GetRequiredService<IOptions<RelationalOptions>>().Value.MaxParameters
            .Should().Be(DeclaredLimit, "the spec runs at the limit it declares");

        // Get, Query In/Nin, UpsertMany and Remove over 35 ids: each statement chunks or lowers at 10 parameters.
        await LargeIdentitySets.AssertUnscoped(PastTheLimit);
        await LargeIdentitySets.AssertScoped(PastTheLimit);
    }
}
