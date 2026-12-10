using Koan.Data.Abstractions.Capabilities;
using DuckDB.NET.Data;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Sources;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Data.Core.Sorting;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Koan.Testing.Shared;

namespace Koan.Data.Connector.DuckDb.Tests.Specs.Columns;

/// <summary>
/// DATA-0183: DuckDB Columns binding over native DuckDB column types (<c>BIGINT</c> sequence key,
/// <c>DATE</c>, <c>TIME</c>, <c>TIMESTAMP</c>, <c>TIMESTAMPTZ</c>, <c>UUID</c>, <c>DECIMAL</c>, <c>BOOLEAN</c>,
/// <c>INTEGER</c> enum, <c>JSON</c>), proving native temporal pushdown, native ordering receipts, and
/// DuckDB.NET <c>DateTimeOffset</c> fidelity.
/// </summary>
public sealed class DuckDbColumnsNativeTypesSpec
{
    private const string TableName = "native_events";

    [Fact]
    public async Task Native_temporal_uuid_enum_and_json_types_roundtrip_and_push_down_orders_and_filters()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-duckdb-native-{Guid.CreateVersion7():n}.duckdb");
        var cs = $"Data Source={dbPath}";
        try
        {
            var g1 = Guid.Parse("11111111-1111-4111-8111-111111111111");
            var g2 = Guid.Parse("22222222-2222-4222-8222-222222222222");

            await using (var conn = new DuckDBConnection(cs))
            {
                await conn.OpenAsync(TestContext.Current.CancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $"""
                    CREATE SEQUENCE seq_native_events START 1;
                    CREATE TABLE {TableName} (
                        id BIGINT PRIMARY KEY DEFAULT nextval('seq_native_events'),
                        event_date DATE NOT NULL,
                        event_time TIME NOT NULL,
                        recorded_at TIMESTAMP NOT NULL,
                        updated_at TIMESTAMPTZ NOT NULL,
                        correlation_id UUID NOT NULL,
                        amount DECIMAL(18, 2) NOT NULL,
                        is_settled BOOLEAN NOT NULL,
                        kind INTEGER NOT NULL,
                        tags JSON NOT NULL
                    );
                    INSERT INTO {TableName}
                        (event_date, event_time, recorded_at, updated_at, correlation_id, amount, is_settled, kind, tags)
                    VALUES
                        (DATE '2026-03-01', TIME '08:30:00', TIMESTAMP '2026-03-01 08:30:00', TIMESTAMPTZ '2026-03-01 08:30:00+00',
                         '{g1}', 125.50, TRUE, 1, '["alpha","core"]'),
                        (DATE '2026-03-05', TIME '16:45:00', TIMESTAMP '2026-03-05 16:45:00', TIMESTAMPTZ '2026-03-05 16:45:00+00',
                         '{g2}', 250.75, FALSE, 2, '["beta"]');
                    """;
                await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }

            await using var host = await KoanIntegrationHost.Configure()
                .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["Koan:Environment"] = "Test",
                    ["Koan:Data:Sources:Native:Adapter"] = "duckdb",
                    ["Koan:Data:Sources:Native:ConnectionString"] = cs,
                    ["Koan:Data:Sources:Native:StorageLifecycle"] = StorageLifecycle.External.ToString(),
                    ["Koan:Data:Sources:Native:Access"] = DataSourceAccess.ReadWrite.ToString()
                })
                .ConfigureServices(services => services.AddKoan())
                .Start(TestContext.Current.CancellationToken);
            using var scope = host.Enter();

            // 1. Seeded rows hydrate cleanly to native CLR types
            var first = await NativeEvent.Get(1L);
            first.Should().NotBeNull();
            first!.EventDate.Should().Be(new DateOnly(2026, 3, 1));
            first.EventTime.Should().Be(new TimeOnly(8, 30, 0));
            first.RecordedAt.Should().Be(new DateTime(2026, 3, 1, 8, 30, 0));
            first.UpdatedAt.ToUniversalTime().Should().Be(new DateTimeOffset(2026, 3, 1, 8, 30, 0, TimeSpan.Zero));
            first.CorrelationId.Should().Be(g1);
            first.Amount.Should().Be(125.50m);
            first.IsSettled.Should().BeTrue();
            first.Kind.Should().Be(EventKind.Audit);
            first.Tags.Should().Equal("alpha", "core");

            // 2. Sequence-backed Save inserts and reads back generated BIGINT Id > 0, then updates in place
            var g3 = Guid.Parse("33333333-3333-4333-8333-333333333333");
            var created = await new NativeEvent
            {
                EventDate = new DateOnly(2026, 3, 10),
                EventTime = new TimeOnly(12, 15, 0),
                RecordedAt = new DateTime(2026, 3, 10, 12, 15, 0, DateTimeKind.Utc),
                UpdatedAt = new DateTimeOffset(2026, 3, 10, 12, 15, 0, TimeSpan.Zero),
                CorrelationId = g3,
                Amount = 400.00m,
                IsSettled = true,
                Kind = EventKind.Alert,
                Tags = ["gamma"]
            }.Save();
            created.Id.Should().BeGreaterThan(2L);

            // 3. Native temporal filters & aggregates push down without fallback
            var cutoffDate = new DateOnly(2026, 3, 2);
            var cutoffTs = new DateTime(2026, 3, 2, 0, 0, 0, DateTimeKind.Utc);
            var cutoffDto = new DateTimeOffset(2026, 3, 2, 0, 0, 0, TimeSpan.Zero);

            await PushdownGuard.NothingFallsBack(host.Services, "DuckDb native temporal pushdown", async () =>
            {
                (await NativeEvent.Where(e => e.EventDate > cutoffDate)).Should().HaveCount(2);
                (await NativeEvent.Where(e => e.RecordedAt >= cutoffTs)).Should().HaveCount(2);
                (await NativeEvent.Where(e => e.UpdatedAt > cutoffDto)).Should().HaveCount(2);
                (await NativeEvent.Where(e => e.CorrelationId == g1)).Should().ContainSingle();
                (await NativeEvent.Where(e => e.IsSettled)).Should().HaveCount(2);
                (await NativeEvent.Where(e => e.Kind == EventKind.Audit)).Should().ContainSingle();
            });

            (await NativeEvent.Min(e => e.EventDate)).Should().Be(new DateOnly(2026, 3, 1));
            (await NativeEvent.Max(e => e.UpdatedAt)).ToUniversalTime()
                .Should().Be(new DateTimeOffset(2026, 3, 10, 12, 15, 0, TimeSpan.Zero));

            // 4. Native temporal order receipts: the store judges the order's window
            var queryRepo = (IQueryRepository<NativeEvent, long>)host.Services
                .GetRequiredService<IDataService>()
                .GetRepository<NativeEvent, long>();
            var orderedQuery = QueryDefinition.All
                .WithSort<NativeEvent>(s => s.OrderByDescending(e => e.UpdatedAt).ThenBy(e => e.Id))
                .WithPagination(1, 2);
            var receipt = await queryRepo.Query(orderedQuery);
            receipt.WindowApplied.Should().BeTrue();
            DataCapabilities.For(queryRepo).Window.Judges(orderedQuery.Sort).Should().BeTrue("the store declares it judges this order's window, so it orders and takes the page itself");
            receipt.Items.Select(e => e.EventDate).Should().Equal(new DateOnly(2026, 3, 10), new DateOnly(2026, 3, 5));
        }
        finally
        {
            foreach (var suffix in new[] { "", ".wal" })
            {
                var p = dbPath + suffix;
                KoanTestFolder.DeleteDatabase(p);
            }
        }
    }

    private enum EventKind { Unknown = 0, Audit = 1, Alert = 2 }

    [DataSource("Native")]
    [Storage(Name = TableName, Layout = StorageLayout.Columns)]
    private sealed class NativeEvent : Entity<long>
    {
        public DateOnly EventDate { get; set; }
        public TimeOnly EventTime { get; set; }
        public DateTime RecordedAt { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public Guid CorrelationId { get; set; }
        public decimal Amount { get; set; }
        public bool IsSettled { get; set; }
        public EventKind Kind { get; set; }
        public List<string> Tags { get; set; } = [];
    }
}
