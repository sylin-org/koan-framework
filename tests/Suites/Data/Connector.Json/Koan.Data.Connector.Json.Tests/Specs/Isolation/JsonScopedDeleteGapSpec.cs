using Koan.Data.AdapterSurface.TestKit;

namespace Koan.Data.Connector.Json.Tests.Specs.Isolation;

/// <summary>
/// DATA-0156: Json's file gate carries the scoped delete guard through the check and removal.
/// </summary>
public sealed class JsonScopedDeleteGapSpec(JsonFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<JsonFixture>(fixture, output)
{
    [Fact(DisplayName = "Json: scoped delete guard is carried to the store")]
    public async Task Scoped_delete_guard_is_native()
    {
        RequireBackingStore();
        await using var host = await Boot(ScopedDeleteRace.Declare, ScopedDeleteRace.Configure);
        ScopedDeleteRace.AssertDeclared(host.Services, atStore: true);
    }
}
