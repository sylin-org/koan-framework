namespace Koan.Data.Connector.DynamoDb.Tests.Specs;

/// <summary>
/// <c>Write.BulkUpsert</c> and <c>Write.BulkDelete</c> across the store's real bounds: more rows than one
/// <c>BatchWriteItem</c> (25) and more keys than one <c>BatchGetItem</c> (100) carry, so every chunk boundary
/// and the unprocessed-item follow-up run against the emulator rather than only in the pure batching cells.
/// </summary>
public sealed class DynamoDbBulkChunkingSpec(AwsEmulatorFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<AwsEmulatorFixture>(fixture, output)
{
    // Past 4 write chunks and past 1 read chunk, and not a multiple of either bound.
    private const int Rows = 137;

    public sealed class BulkRow : Entity
    {
        public int Ordinal { get; set; }
    }

    [Fact]
    public async Task Bulk_upsert_read_and_delete_cross_every_chunk_boundary()
    {
        RequireBackingStore();
        await using var host = await BootAsync();
        using var lease = Lease(NewPartition("bulk"));
        var ct = TestContext.Current.CancellationToken;
        var rows = Enumerable.Range(0, Rows).Select(ordinal => new BulkRow
        {
            Id = Guid.CreateVersion7().ToString("n"),
            Ordinal = ordinal
        }).ToArray();
        var ids = rows.Select(row => row.Id).ToArray();

        (await Data<BulkRow, string>.UpsertMany(rows, ct)).Should().Be(Rows);

        var read = await Data<BulkRow, string>.GetMany(ids, ct);
        read.Should().HaveCount(Rows);
        read.Select(row => row?.Ordinal).Should().Equal(rows.Select(row => (int?)row.Ordinal),
            "GetMany answers in request order across BatchGetItem chunks");
        (await Data<BulkRow, string>.Count(ct)).Should().Be(Rows);

        (await Data<BulkRow, string>.DeleteMany(ids, ct)).Should().Be(Rows);

        (await Data<BulkRow, string>.GetMany(ids, ct)).Should().OnlyContain(row => row == null);
        (await Data<BulkRow, string>.Count(ct)).Should().Be(0);
    }
}
