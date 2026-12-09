using Koan.Data.AdapterSurface.TestKit;

namespace Koan.Data.Connector.Sqlite.Tests.Specs;

/// <summary>
/// DATA-0162 on the real Sqlite adapter: In and Nin over every scalar type answer what Eq answers member by member, on document
/// fields and typed columns, with sets just past a declared parameter limit and two sets in one statement, executed by the
/// store with pushdown required (<see cref="SetMembershipConvergence"/>). The conformance kit runs the same oracle without
/// requiring pushdown; the sets of thousands are the Saturation project's (TEST-0004).
/// </summary>
public sealed class SqliteSetMembershipConvergenceSpec(SqliteFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<SqliteFixture>(fixture, output), IClassFixture<SqliteFixture>
{
    [Fact(DisplayName = "Sqlite: set filters answer what Eq answers at every size")]
    public async Task Set_filters_converge()
    {
        RequireBackingStore();
        await using var host = await Boot(DeclaredBounds.SmallLimit, SetMembershipConvergence.Declare);
        await SetMembershipConvergence.AssertConverges(host.Services, includeLarge: false);
    }
}
