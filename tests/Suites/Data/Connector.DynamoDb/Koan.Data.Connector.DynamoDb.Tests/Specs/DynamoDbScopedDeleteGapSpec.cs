using Koan.Data.AdapterSurface.TestKit;

namespace Koan.Data.Connector.DynamoDb.Tests.Specs;

/// <summary>
/// DATA-0156: DynamoDB implements optimistic revisioned delete (<c>DeleteItem</c> conditioned on <c>rev</c>), so a
/// scoped delete is atomic at the store and refuses a competing scope transition.
/// </summary>
public sealed class DynamoDbScopedDeleteGapSpec(AwsEmulatorFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<AwsEmulatorFixture>(fixture, output)
{
    [Fact(DisplayName = "DynamoDb: the axis report declares that scoped deletes are carried atomically to the store")]
    public async Task Scoped_delete_is_declared_at_store_and_atomic()
    {
        RequireBackingStore();
        await using var host = await Boot(ScopedDeleteRace.Declare, ScopedDeleteRace.Configure);
        ScopedDeleteRace.AssertDeclared(host.Services, atStore: true);
        await ScopedDeleteRace.AssertAtomic();
    }
}
