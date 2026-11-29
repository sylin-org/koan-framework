using Koan.Data.AdapterSurface.TestKit;

namespace Koan.Data.Connector.DynamoDb.Tests.Specs;

/// <summary>
/// DATA-0156: DynamoDB implements no conditional delete, so a scoped delete issued through the facade is a
/// check-then-delete, not one store-side statement. The gap is declared rather than hidden: the axis report says
/// the delete is not carried to the store. <see cref="ScopedDeleteRace.AssertAtomicAsync"/> is therefore not hosted;
/// it would fail by design until the adapter carries the scope into a conditional <c>DeleteItem</c>.
/// </summary>
public sealed class DynamoDbScopedDeleteGapSpec(AwsEmulatorFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<AwsEmulatorFixture>(fixture, output)
{
    [Fact(DisplayName = "DynamoDb: the axis report declares that scoped deletes are checked first, not carried to the store")]
    public async Task Scoped_delete_gap_is_declared()
    {
        RequireBackingStore();
        await using var host = await BootAsync(ScopedDeleteRace.Declare, ScopedDeleteRace.Configure);
        ScopedDeleteRace.AssertDeclared(host.Services, atStore: false);
    }
}
