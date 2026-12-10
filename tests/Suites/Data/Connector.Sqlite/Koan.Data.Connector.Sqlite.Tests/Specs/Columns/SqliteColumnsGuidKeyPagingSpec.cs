using Koan.Data.Abstractions.Capabilities;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Sorting;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Koan.Testing.Shared;

namespace Koan.Data.Connector.Sqlite.Tests.Specs.Columns;

/// <summary>
/// DATA-0183 trap 6: an EF Core SQLite table with <c>"Id" TEXT NOT NULL PRIMARY KEY</c> holding upper-case Guids
/// bound to <c>Entity&lt;Guid&gt;</c> must push down <c>Page</c>, <c>FirstPage</c>, <c>QueryStream</c>,
/// <c>AllStream</c> and DATA-0170 <see cref="Keyset{TEntity}"/> pages in one stable order with
/// the store judging each window (READ-WINDOW).
/// </summary>
public sealed class SqliteColumnsGuidKeyPagingSpec
{
    private const string TableName = "ef_guid_items";

    [Fact]
    public async Task Guid_text_pk_supports_paging_streaming_and_keyset_with_store_sort_and_pagination_receipts()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-guidkey-{Guid.CreateVersion7():n}.db");
        var cs = $"Data Source={dbPath};Pooling=False";
        try
        {
            var ids = new[]
            {
                Guid.Parse("11111111-1111-4111-8111-111111111111"),
                Guid.Parse("22222222-2222-4222-8222-222222222222"),
                Guid.Parse("33333333-3333-4333-8333-333333333333"),
                Guid.Parse("44444444-4444-4444-8444-444444444444"),
                Guid.Parse("55555555-5555-4555-8555-555555555555")
            };

            await using (var conn = new SqliteConnection(cs))
            {
                await conn.OpenAsync(TestContext.Current.CancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $"""
                    CREATE TABLE "{TableName}" (
                        "Id" TEXT NOT NULL PRIMARY KEY,
                        "Label" TEXT NOT NULL
                    );
                    INSERT INTO "{TableName}" ("Id", "Label") VALUES
                        ('{ids[2].ToString("D").ToUpperInvariant()}', 'charlie'),
                        ('{ids[0].ToString("D").ToUpperInvariant()}', 'alpha'),
                        ('{ids[4].ToString("D").ToUpperInvariant()}', 'echo'),
                        ('{ids[1].ToString("D").ToUpperInvariant()}', 'bravo'),
                        ('{ids[3].ToString("D").ToUpperInvariant()}', 'delta');
                    """;
                await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }

            await using var host = await KoanIntegrationHost.Configure()
                .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["Koan:Environment"] = "Test",
                    ["Koan:Data:Sources:GuidSource:Adapter"] = "sqlite",
                    ["Koan:Data:Sources:GuidSource:ConnectionString"] = cs,
                    ["Koan:Data:Sources:GuidSource:StorageLifecycle"] = StorageLifecycle.External.ToString(),
                    ["Koan:Data:Sources:GuidSource:Access"] = DataSourceAccess.ReadWrite.ToString()
                })
                .ConfigureServices(services => services.AddKoan())
                .Start(TestContext.Current.CancellationToken);
            using var scope = host.Enter();

            // Direct verification: the store judges the Id-ordered window and the page is taken in it.
            var repo = (IQueryRepository<GuidRow, Guid>)host.Services
                .GetRequiredService<IDataService>()
                .GetRepository<GuidRow, Guid>();
            var idOrderedQuery = QueryDefinition.All
                .WithSort<GuidRow>(s => s.OrderBy(r => r.Id))
                .WithPagination(1, 2);
            var receipt = await repo.Query(idOrderedQuery);
            receipt.WindowApplied.Should().BeTrue();
            DataCapabilities.For(repo).Window.Judges(idOrderedQuery.Sort).Should().BeTrue("the store declares it judges this order's window, so it orders and takes the page itself");

            // FirstPage / Page
            var firstPage = await GuidRow.FirstPage(2, "Id");
            var secondPage = await GuidRow.Page(2, 2, "Id");
            var thirdPage = await GuidRow.Page(3, 2, "Id");
            firstPage.Select(r => r.Id).Should().Equal(ids[0], ids[1]);
            secondPage.Select(r => r.Id).Should().Equal(ids[2], ids[3]);
            thirdPage.Select(r => r.Id).Should().Equal(ids[4]);

            // AllStream
            var streamedAll = new List<Guid>();
            await foreach (var item in GuidRow.AllStream("Id", batchSize: 2, ct: TestContext.Current.CancellationToken))
                streamedAll.Add(item.Id);
            streamedAll.Should().Equal(ids);

            // QueryStream
            var streamedFiltered = new List<Guid>();
            await foreach (var item in GuidRow.QueryStream(r => r.Label != "bravo", "Id", batchSize: 2, ct: TestContext.Current.CancellationToken))
                streamedFiltered.Add(item.Id);
            streamedFiltered.Should().Equal(ids[0], ids[2], ids[3], ids[4]);

            // DATA-0170 Keyset page
            var order = Keyset<GuidRow>.By(o => o.OrderBy(r => r.Id));
            var keysetSeen = new List<Guid>();
            KeysetKey? cursor = null;
            do
            {
                var kp = await GuidRow.Page(order, cursor, 2, TestContext.Current.CancellationToken);
                keysetSeen.AddRange(kp.Items.Select(r => r.Id));
                cursor = kp.Next;
            } while (cursor is not null);

            keysetSeen.Should().Equal(ids);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            KoanTestFolder.DeleteDatabase(dbPath);
        }
    }

    [DataSource("GuidSource")]
    [Storage(Name = TableName, Layout = StorageLayout.Columns)]
    private sealed class GuidRow : Entity<Guid>
    {
        public string Label { get; set; } = "";
    }
}
