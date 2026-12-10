using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Koan.Testing.Shared;

namespace Koan.Data.Connector.Sqlite.Tests.Specs;

[DataSource(SqliteConcurrentAddColumnSpec.RaceSource)]
public class RaceColumned : Entity
{
    public string Code { get; set; } = "";
    public string Note { get; set; } = "";
}

/// <summary>
/// Decision E (v2.1): two replicas sharing one SQLite file evolve the same table. The orchestrator describes the table
/// outside any lock and then adds each column it did not find, and SQLite has no <c>ADD COLUMN IF NOT EXISTS</c>, so the
/// re-check and the <c>ALTER TABLE</c> must run under one write lock: otherwise the other replica's column lands between
/// them and Koan's bare <c>ALTER TABLE ... ADD COLUMN</c> fails with "duplicate column name".
///
/// <para>Modelled on <see cref="SqliteConcurrentIndexProvisioningSpec"/>. Koan creates and evolves a table under an
/// explicit map, and an entity that names its own source is provisioned at its first use rather than at boot (ARCH-0142),
/// so the race is staged on that first use: the Save below. The same map on a second source warms every compiled plan
/// first, so the raced save reaches the lock promptly. The other replica is a raw connection that created the table
/// without <c>NOTE</c>, holds the write lock across Koan's provisioning, and adds <c>NOTE</c> itself before it lets go.</para>
/// </summary>
public sealed class SqliteConcurrentAddColumnSpec
{
    internal const string RaceSource = "AddColumnRace";
    private const string WarmSource = "AddColumnWarm";
    private const string Table = "KOAN_RACE_COLUMNED";
    private const string KeyColumn = "ID";
    private const string CodeColumn = "CODE";
    private const string NoteColumn = "NOTE";

    // Far longer than the hold below (about half a second), so Koan waits the other replica out instead of timing out.
    private const string BusyTimeout = "00:00:30";

    private static string NewFile(string label) =>
        Path.Combine(Path.GetTempPath(), $"koan-sqlite-addcolumn-{label}-{Guid.CreateVersion7():n}.db");

    private static Task<IntegrationHost> Boot(string target, string warm) => KoanIntegrationHost.Configure()
        .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
            ["Koan:Data:Sources:Default:ConnectionString"] = $"Data Source={warm}",
            [$"Koan:Data:Sources:{WarmSource}:Adapter"] = "sqlite",
            [$"Koan:Data:Sources:{WarmSource}:ConnectionString"] = $"Data Source={warm}",
            [$"Koan:Data:Sources:{RaceSource}:Adapter"] = "sqlite",
            [$"Koan:Data:Sources:{RaceSource}:ConnectionString"] = $"Data Source={target}",
            ["Koan:Data:Sqlite:BusyTimeout"] = BusyTimeout,
        })
        .ConfigureServices(services => services.AddKoan(koan =>
        {
            foreach (var source in new[] { RaceSource, WarmSource })
                koan.Data.Source(source).Map<RaceColumned>(map => map
                    .Container(Table)
                    .Key(row => row.Id).Name(KeyColumn)
                    .Property(row => row.Code).Name(CodeColumn)
                    .Property(row => row.Note).Name(NoteColumn));
        }))
        .Start(TestContext.Current.CancellationToken);

    private static SqliteConnection Raw(string file)
    {
        var connection = new SqliteConnection($"Data Source={file};Pooling=False");
        connection.Open();
        return connection;
    }

    private static void Delete(string file)
    {
        SqliteConnection.ClearAllPools();
        foreach (var path in new[] { file, file + "-wal", file + "-shm", file + "-journal" })
            KoanTestFolder.DeleteDatabase(path);
    }

    [Fact(DisplayName = "Sqlite: a column another replica adds mid-provisioning is found, not added twice")]
    public async Task A_column_another_replica_adds_while_koan_provisions_is_found_not_added_twice()
    {
        var ct = TestContext.Current.CancellationToken;
        var target = NewFile("target");
        var warm = NewFile("warm");
        try
        {
            // The other replica created the table without NOTE and nothing else yet.
            using (var connection = Raw(target))
            {
                using (var wal = connection.CreateCommand())
                {
                    wal.CommandText = "PRAGMA journal_mode=WAL";
                    ((string?)wal.ExecuteScalar()).Should().Be("wal", "a reader must not wait on the held write lock");
                }
                using var create = connection.CreateCommand();
                create.CommandText = $"CREATE TABLE \"{Table}\" (\"{KeyColumn}\" TEXT NOT NULL, \"{CodeColumn}\" TEXT, " +
                                     $"PRIMARY KEY (\"{KeyColumn}\"))";
                create.ExecuteNonQuery();
            }

            await using var host = await Boot(target, warm);

            // The same map on another source compiles everything provisioning needs, so the raced save reaches the lock
            // promptly.
            await Task.Run(async () =>
            {
                using (EntityContext.Source(WarmSource))
                    await new RaceColumned { Id = "warm", Code = "w", Note = "w" }.Save(ct);
            }, ct);

            using var holder = Raw(target);
            var hold = holder.BeginTransaction(deferred: false); // BEGIN IMMEDIATE: the write lock, held.
            Task<RaceColumned> save;
            try
            {
                // Off the test thread: the driver waits out SQLITE_BUSY synchronously, and only this thread can let go.
                save = Task.Run(
                    async () => await new RaceColumned { Id = "raced", Code = "x", Note = "n" }.Save(ct),
                    ct);

                // No signal leaves SQLite's busy wait, so a bounded grace lets provisioning reach the lock.
                await Task.WhenAny(save, Task.Delay(TimeSpan.FromMilliseconds(500), ct));
                save.IsCompleted.Should().BeFalse(
                    "the save adds the missing column and writes its row, and both wait on the held write lock");

                using (var add = holder.CreateCommand())
                {
                    add.Transaction = hold;
                    add.CommandText = $"ALTER TABLE \"{Table}\" ADD COLUMN \"{NoteColumn}\" TEXT";
                    add.ExecuteNonQuery();
                }
                hold.Commit();
            }
            finally
            {
                hold.Dispose();
            }

            var finished = await Task.WhenAny(save, Task.Delay(TimeSpan.FromSeconds(60), ct));
            finished.Should().BeSameAs(save, "the save must end once the other replica lets go of the lock");
            var raced = async () => await save;
            await raced.Should().NotThrowAsync(
                "Koan must find the column the other replica added; before the fix the re-check did not run under the " +
                "write lock and ALTER TABLE failed with 'duplicate column name'");

            using (var connection = Raw(target))
            {
                using (var columns = connection.CreateCommand())
                {
                    columns.CommandText = $"SELECT COUNT(1) FROM pragma_table_info('{Table}') WHERE name = @name";
                    columns.Parameters.AddWithValue("@name", NoteColumn);
                    ((long)columns.ExecuteScalar()!).Should().Be(1, "one replica's column, not two attempts at it");
                }
                using (var rows = connection.CreateCommand())
                {
                    rows.CommandText = $"SELECT \"{NoteColumn}\" FROM \"{Table}\" WHERE \"{KeyColumn}\" = 'raced'";
                    ((string?)rows.ExecuteScalar()).Should().Be("n", "the raced save wrote its row into the shared column");
                }
            }
        }
        finally
        {
            Delete(target);
            Delete(warm);
        }
    }
}
