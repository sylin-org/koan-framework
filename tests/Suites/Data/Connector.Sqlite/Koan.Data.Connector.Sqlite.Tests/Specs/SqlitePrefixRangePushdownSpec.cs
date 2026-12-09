using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.AdapterSurface.TestKit;

namespace Koan.Data.Connector.Sqlite.Tests.Specs;

public sealed class SqlitePrefixRangePushdownSpec(SqliteFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<SqliteFixture>(fixture, output), IClassFixture<SqliteFixture>
{
    [Storage(Name = "KOAN_PREFIX_PROBE")]
    public sealed class PrefixProbe : Entity<string>
    {
        [Index]
        public string Category { get; set; } = "";
        public string Label { get; set; } = "";
    }

    private static readonly PrefixProbe[] Corpus =
    [
        new() { Id = "google.tts", Category = "audio.tts", Label = "TTS" },
        new() { Id = "google.asr", Category = "audio.asr", Label = "ASR" },
        new() { Id = "Google.Upper", Category = "Audio.Upper", Label = "Case" },
        new() { Id = "google/slash", Category = "audio/slash", Label = "Slash" },
        new() { Id = "google0", Category = "audio0", Label = "Digit" },
        new() { Id = "openai.chat", Category = "text.chat", Label = "Chat" }
    ];

    [Fact]
    public async Task StartsWith_and_CompareOrdinal_push_down_without_fallback_and_preserve_ordinal_semantics()
    {
        RequireBackingStore();
        await using var host = await Boot();
        var ct = TestContext.Current.CancellationToken;
        using var partition = Lease(NewPartition("prefix"));
        await PrefixProbe.UpsertMany(Corpus, ct);

        await PushdownGuard.NothingFallsBack(host.Services, "SQLite prefix and ordinal range pushdown", async () =>
        {
            var byId = await PrefixProbe.Where(x => x.Id.StartsWith("google.")).ToList(ct);
            byId.Select(static x => x.Id).Order().Should().Equal("google.asr", "google.tts");

            var byCategory = await PrefixProbe.Where(x => x.Category.StartsWith("audio.")).ToList(ct);
            byCategory.Select(static x => x.Id).Order().Should().Equal("google.asr", "google.tts");

            var byOrdinalRange = await PrefixProbe
                .Where(x => string.CompareOrdinal(x.Id, "google.") >= 0 && string.CompareOrdinal(x.Id, "google/") < 0)
                .ToList(ct);
            byOrdinalRange.Select(static x => x.Id).Order().Should().Equal("google.asr", "google.tts");
        });
    }

    [Fact]
    public async Task Explain_query_plan_uses_btree_search_on_primary_key_and_indexed_json_property()
    {
        RequireBackingStore();
        await using var host = await Boot();
        var ct = TestContext.Current.CancellationToken;
        foreach (var existing in await PrefixProbe.All(ct))
            await existing.Remove(ct);
        await PrefixProbe.UpsertMany(Corpus, ct);

        var pkPlan = await Data<PrefixProbe, string>.Execute<Dictionary<string, object?>[]>(
            InstructionSql.Query(
                "EXPLAIN QUERY PLAN SELECT \"Id\" FROM \"KOAN_PREFIX_PROBE\" AS koan_row " +
                "WHERE (koan_row.\"Id\" >= @p0 COLLATE BINARY AND koan_row.\"Id\" < @p1 COLLATE BINARY)",
                DataOperationEffect.Read,
                new Dictionary<string, object?> { ["p0"] = "google.", ["p1"] = "google/" }),
            ct);
        pkPlan.Select(static r => Convert.ToString(r["detail"]) ?? string.Empty)
            .Should().Contain(d => d.Contains("SEARCH", StringComparison.OrdinalIgnoreCase)
                && !d.Contains("SCAN", StringComparison.OrdinalIgnoreCase));

        var indexPlan = await Data<PrefixProbe, string>.Execute<Dictionary<string, object?>[]>(
            InstructionSql.Query(
                "EXPLAIN QUERY PLAN SELECT \"Id\" FROM \"KOAN_PREFIX_PROBE\" AS koan_row " +
                "WHERE (json_extract(koan_row.\"Json\", '$.\"Category\"') >= @p0 COLLATE BINARY " +
                "AND json_extract(koan_row.\"Json\", '$.\"Category\"') < @p1 COLLATE BINARY)",
                DataOperationEffect.Read,
                new Dictionary<string, object?> { ["p0"] = "audio.", ["p1"] = "audio/" }),
            ct);
        indexPlan.Select(static r => Convert.ToString(r["detail"]) ?? string.Empty)
            .Should().Contain(d => d.Contains("SEARCH", StringComparison.OrdinalIgnoreCase)
                && d.Contains("USING INDEX", StringComparison.OrdinalIgnoreCase));
    }
}
