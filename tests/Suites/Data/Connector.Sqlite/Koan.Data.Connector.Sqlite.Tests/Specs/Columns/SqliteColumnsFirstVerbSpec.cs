using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core.Querying;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Koan.Testing.Shared;

namespace Koan.Data.Connector.Sqlite.Tests.Specs.Columns;

/// <summary>
/// DATA-0183: verifies every relational verb works as the VERY FIRST operation on a fresh host for a Columns
/// entity, without throwing the <c>"Koan defect: ... was read before it was bound"</c> error.
/// </summary>
public sealed class SqliteColumnsFirstVerbSpec
{
    public static TheoryData<string, Func<IServiceProvider, Task>> FirstVerbs()
    {
        var data = new TheoryData<string, Func<IServiceProvider, Task>>();
        data.Add("Get", async _ => (await FirstVerbRow.Get("r1"))!.Name.Should().Be("Ada"));
        data.Add("GetMany", async _ => (await FirstVerbRow.Get(["r1", "r2"])).Should().HaveCount(2));
        data.Add("All", async _ => (await FirstVerbRow.All()).Should().HaveCount(2));
        data.Add("Query(predicate)", async _ => (await FirstVerbRow.Query(r => r.Score > 10)).Should().ContainSingle());
        data.Add("Query(json)", async _ => (await FirstVerbRow.Query("{\"Name\":\"Ada\"}")).Should().ContainSingle());
        data.Add("QueryRaw", async _ => (await Data<FirstVerbRow, string>.QueryRaw("1 = 1")).Should().HaveCount(2));
        data.Add("Count", async _ => (await FirstVerbRow.Count.Exact()).Should().Be(2));
        data.Add("First", async _ => (await FirstVerbRow.First()).Should().NotBeNull());
        data.Add("FirstPage", async _ => (await FirstVerbRow.FirstPage(1, "Name")).Should().ContainSingle());
        data.Add("Page", async _ => (await FirstVerbRow.Page(1, 2, "Name")).Should().HaveCount(2));
        data.Add("AllStream", async _ =>
        {
            var items = new List<FirstVerbRow>();
            await foreach (var row in FirstVerbRow.AllStream("Id", batchSize: 1)) items.Add(row);
            items.Should().HaveCount(2);
        });
        data.Add("QueryStream", async _ =>
        {
            var items = new List<FirstVerbRow>();
            await foreach (var row in FirstVerbRow.QueryStream(r => r.Score >= 10, "Id", batchSize: 1)) items.Add(row);
            items.Should().HaveCount(2);
        });
        data.Add("KeysetPage", async _ =>
        {
            var kp = await FirstVerbRow.Page(Keyset<FirstVerbRow>.By("Name"), (KeysetKey?)null, 1);
            kp.Items.Should().ContainSingle();
        });
        data.Add("Exists", async _ => (await FirstVerbRow.Exists(r => r.Name == "Ada")).Should().BeTrue());
        data.Add("Sum", async _ => (await FirstVerbRow.Sum(r => r.Score)).Should().Be(30));
        data.Add("Avg", async _ => (await FirstVerbRow.Avg(r => r.Score)).Should().Be(15d));
        data.Add("Min", async _ => (await FirstVerbRow.Min(r => r.Score)).Should().Be(10));
        data.Add("Max", async _ => (await FirstVerbRow.Max(r => r.Score)).Should().Be(20));
        data.Add("Select", async _ => (await FirstVerbRow.Select(r => r.Name).ToList()).Should().HaveCount(2));
        data.Add("Save", async _ =>
        {
            var saved = await new FirstVerbRow { Id = "r3", Name = "Linus", Score = 30 }.Save();
            saved.Id.Should().Be("r3");
        });
        data.Add("Insert", async _ =>
        {
            var res = await FirstVerbRow.Insert(new FirstVerbRow { Id = "r3", Name = "Linus", Score = 30 });
            res.Outcome.Should().Be(MutationOutcome.Inserted);
        });
        data.Add("UpsertWithOutcome", async _ =>
        {
            var res = await FirstVerbRow.UpsertWithOutcome(new FirstVerbRow { Id = "r1", Name = "Ada2", Score = 15 });
            res.Outcome.Should().Be(MutationOutcome.Updated);
        });
        data.Add("UpsertMany", async _ =>
            (await FirstVerbRow.UpsertMany([new FirstVerbRow { Id = "r3", Name = "Linus", Score = 30 }])).Should().Be(1));
        data.Add("Batch", async _ =>
        {
            var res = await FirstVerbRow.Batch()
                .Add(new FirstVerbRow { Id = "r3", Name = "Linus", Score = 30 })
                .Save();
            res.Added.Should().Be(1);
        });
        data.Add("ReplaceIf", async _ =>
            (await Data<FirstVerbRow, string>.ReplaceIf(new FirstVerbRow { Id = "r1", Name = "Ada2", Score = 11 }, r => r.Name == "Ada")).Should().BeTrue());
        data.Add("DeleteIf", async _ =>
            (await Data<FirstVerbRow, string>.DeleteIf("r1", r => r.Name == "Ada")).Should().BeTrue());
        data.Add("Remove", async _ => (await FirstVerbRow.Remove("r1")).Should().BeTrue());
        data.Add("DeleteMany", async _ => (await Data<FirstVerbRow, string>.DeleteMany(["r1", "r2"])).Should().Be(2));
        data.Add("DeleteWhere", async _ => (await Data<FirstVerbRow, string>.DeleteWhere(Filter.Eq("Name", "Ada"))).Should().Be(1));
        data.Add("DeleteAll", async _ => (await Data<FirstVerbRow, string>.DeleteAll()).Should().Be(2));
        data.Add("RemoveAll(Safe)", async _ => (await FirstVerbRow.RemoveAll(RemoveStrategy.Safe)).Should().Be(2));
        data.Add("SchemaValidate", async _ =>
        {
            var report = await Data<FirstVerbRow, string>.Execute<IReadOnlyDictionary<string, object?>>(
                new Instruction(RelationalInstructions.SchemaValidate));
            report["State"].Should().Be("Healthy");
        });
        data.Add("EnsureReady", async sp =>
            await sp.GetRequiredService<IDataService>().GetRepository<FirstVerbManagedRow, string>().EnsureReady());
        data.Add("SchemaInvestigate", async _ =>
        {
            var report = await FirstVerbRow.Schema.Investigate();
            report.ReadsServiceable.Should().BeTrue();
        });
        return data;
    }

    [Theory(DisplayName = "Sqlite Columns: every verb succeeds as the first operation on a fresh host")]
    [MemberData(nameof(FirstVerbs))]
    public async Task First_operation_on_fresh_host_binds_columns_without_defect(string verb, Func<IServiceProvider, Task> execute)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-firstverb-{Guid.CreateVersion7():n}.db");
        var cs = $"Data Source={dbPath};Pooling=False";
        try
        {
            await using (var conn = new SqliteConnection(cs))
            {
                await conn.OpenAsync(TestContext.Current.CancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE first_verb_rows (
                        id TEXT NOT NULL PRIMARY KEY,
                        name TEXT NOT NULL,
                        score INTEGER NOT NULL
                    );
                    INSERT INTO first_verb_rows (id, name, score) VALUES
                        ('r1', 'Ada', 10),
                        ('r2', 'Grace', 20);
                    """;
                await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }

            await using var host = await KoanIntegrationHost.Configure()
                .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["Koan:Environment"] = "Test",
                    ["Koan:Data:Sources:FirstVerb:Adapter"] = "sqlite",
                    ["Koan:Data:Sources:FirstVerb:ConnectionString"] = cs,
                    ["Koan:Data:Sources:FirstVerb:StorageLifecycle"] = StorageLifecycle.External.ToString(),
                    ["Koan:Data:Sources:FirstVerb:Access"] = DataSourceAccess.ReadWrite.ToString(),
                    ["Koan:Data:Sources:FirstVerbManaged:Adapter"] = "sqlite",
                    ["Koan:Data:Sources:FirstVerbManaged:ConnectionString"] = cs,
                    ["Koan:Data:Sources:FirstVerbManaged:StorageLifecycle"] = StorageLifecycle.Managed.ToString(),
                    ["Koan:Data:Sources:FirstVerbManaged:Access"] = DataSourceAccess.ReadWrite.ToString()
                })
                .ConfigureServices(services => services.AddKoan())
                .Start(TestContext.Current.CancellationToken);
            using var scope = host.Enter();

            var act = () => execute(host.Services);
            await act.Should().NotThrowAsync($"verb '{verb}' must obtain its plan via BoundPlan(ct)");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            KoanTestFolder.DeleteDatabase(dbPath);
        }
    }

    [DataSource("FirstVerb")]
    [Storage(Name = "first_verb_rows", Layout = StorageLayout.Columns)]
    private sealed class FirstVerbRow : Entity
    {
        public string Name { get; set; } = "";
        public int Score { get; set; }
    }

    [DataSource("FirstVerbManaged")]
    [Storage(Name = "first_verb_rows", Layout = StorageLayout.Columns)]
    private sealed class FirstVerbManagedRow : Entity
    {
        public string Name { get; set; } = "";
        public int Score { get; set; }
    }
}
