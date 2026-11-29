namespace Koan.Data.Connector.DynamoDb.Tests.Specs;

/// <summary>
/// DynamoDB declares conditional replacement (<c>Write.ConditionalReplace</c>): the guard is evaluated against the
/// consistently read item and the replace is a <c>PutItem</c> conditioned on that item's fence, so it lands only
/// on the state the guard saw. A met guard replaces, an unmet guard refuses and leaves the row untouched, and a
/// missing row is refused without being created. The lost-race leg (a fence lost on every attempt throws the
/// named concurrency error) has no deterministic hook through the facade and is not exercised here.
/// </summary>
public sealed class DynamoDbConditionalReplaceSpec(AwsEmulatorFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<AwsEmulatorFixture>(fixture, output)
{
    public sealed class Revisioned : Entity
    {
        public string Revision { get; set; } = "";
        public string Text { get; set; } = "";
    }

    [Fact]
    public async Task A_met_guard_replaces_and_an_unmet_guard_leaves_the_row_untouched()
    {
        RequireBackingStore();
        await using var host = await BootAsync();
        using var lease = Lease(NewPartition("cas"));
        var row = await new Revisioned { Revision = "first", Text = "original" }.Save();

        var replaced = await new Revisioned { Id = row.Id, Revision = "second", Text = "replaced" }
            .ReplaceIf(stored => stored.Revision == "first");
        var stale = await new Revisioned { Id = row.Id, Revision = "third", Text = "stale" }
            .ReplaceIf(stored => stored.Revision == "first");

        replaced.Should().BeTrue();
        stale.Should().BeFalse("the stored row no longer matches the guard");
        var stored = await Revisioned.Get(row.Id);
        stored!.Revision.Should().Be("second");
        stored.Text.Should().Be("replaced");
    }

    [Fact]
    public async Task A_missing_row_is_refused_and_not_created()
    {
        RequireBackingStore();
        await using var host = await BootAsync();
        using var lease = Lease(NewPartition("cas-missing"));
        var id = Guid.CreateVersion7().ToString("n");

        var replaced = await new Revisioned { Id = id, Revision = "first", Text = "ghost" }
            .ReplaceIf(stored => stored.Revision == "first");

        replaced.Should().BeFalse("conditional replacement never inserts");
        (await Revisioned.Get(id)).Should().BeNull();
    }
}
