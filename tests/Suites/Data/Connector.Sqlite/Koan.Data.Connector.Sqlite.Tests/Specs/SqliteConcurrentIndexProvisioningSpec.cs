using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Koan.Testing.Shared;

namespace Koan.Data.Connector.Sqlite.Tests.Specs;

[Storage(Name = "KOAN_RACE_INDEXED")]
public class RaceIndexed : Entity
{
    [Index] public string Code { get; set; } = "";
}

/// <summary>
/// Two replicas sharing one SQLite file provision the same index. Koan inspects <c>sqlite_master</c> and then creates
/// what it did not find, so the inspection and the change must run under one write lock: otherwise the other replica's
/// index lands between them and Koan's bare <c>CREATE INDEX</c> fails with "index ... already exists".
///
/// <para>Every discovered entity's own table is provisioned before the host reports started (ARCH-0142), so the race is
/// staged on a partition table, which is provisioned at its first use: the Save below. The other replica is a raw
/// connection that holds the write lock across Koan's provisioning and creates the index itself before it lets go.</para>
/// </summary>
public sealed class SqliteConcurrentIndexProvisioningSpec
{
    private const string Root = "KOAN_RACE_INDEXED";

    // Far longer than the hold below (about half a second), so Koan waits the other replica out instead of timing out.
    private const string BusyTimeout = "00:00:30";

    private static string NewFile(string label) =>
        Path.Combine(Path.GetTempPath(), $"koan-sqlite-race-{label}-{Guid.CreateVersion7():n}.db");

    private static Task<IntegrationHost> Boot(string file) => KoanIntegrationHost.Configure()
        .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
            ["Koan:Data:Sources:Default:ConnectionString"] = $"Data Source={file}",
            ["Koan:Data:Sqlite:BusyTimeout"] = BusyTimeout,
        })
        .ConfigureServices(services => services.AddKoan())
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

    [Fact(DisplayName = "Sqlite: an index another replica creates mid-provisioning is found, not created twice")]
    public async Task An_index_another_replica_creates_while_koan_provisions_is_found_not_created_twice()
    {
        var ct = TestContext.Current.CancellationToken;
        var partition = $"race-{Guid.CreateVersion7():n}";
        var reference = NewFile("reference");
        var target = NewFile("target");
        try
        {
            // The reference file shows the exact table and index Koan provisions for the partition.
            await using (var host = await Boot(reference))
            {
                using (EntityContext.Partition(partition))
                    await new RaceIndexed { Id = "reference", Code = "r" }.Save(ct);
            }
            SqliteConnection.ClearAllPools();

            string table, createTable, index, createIndex;
            using (var connection = Raw(reference))
            {
                var tables = new List<(string Name, string Sql)>();
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT name, sql FROM sqlite_master WHERE type = 'table' " +
                                          "AND instr(name, @root) = 1 AND instr(name, @partition) > 0";
                    command.Parameters.AddWithValue("@root", Root);
                    command.Parameters.AddWithValue("@partition", partition);
                    using var reader = command.ExecuteReader();
                    while (reader.Read()) tables.Add((reader.GetString(0), reader.GetString(1)));
                }
                tables.Should().ContainSingle("the partition's Save provisions one table of its own");
                (table, createTable) = tables[0];

                var indexes = new List<(string Name, string Sql)>();
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = "SELECT name, sql FROM sqlite_master " +
                                          "WHERE type = 'index' AND tbl_name = @table AND sql IS NOT NULL";
                    command.Parameters.AddWithValue("@table", table);
                    using var reader = command.ExecuteReader();
                    while (reader.Read()) indexes.Add((reader.GetString(0), reader.GetString(1)));
                }
                indexes.Should().ContainSingle("RaceIndexed declares one [Index]");
                (index, createIndex) = indexes[0];
            }

            await using var targetHost = await Boot(target);
            using (var connection = Raw(target))
            using (var wal = connection.CreateCommand())
            {
                wal.CommandText = "PRAGMA journal_mode=WAL";
                ((string?)wal.ExecuteScalar()).Should().Be("wal", "a reader must not wait on the held write lock");
            }

            // A first save in another partition compiles everything provisioning needs, so the raced save reaches the
            // lock promptly.
            await Task.Run(async () =>
            {
                using (EntityContext.Partition($"warm-{Guid.CreateVersion7():n}"))
                    await new RaceIndexed { Id = "warm", Code = "w" }.Save(ct);
            }, ct);

            // The other replica created the table and nothing else yet.
            using (var connection = Raw(target))
            using (var create = connection.CreateCommand())
            {
                create.CommandText = createTable;
                create.ExecuteNonQuery();
            }

            using var holder = Raw(target);
            var hold = holder.BeginTransaction(deferred: false); // BEGIN IMMEDIATE: the write lock, held.
            Task<RaceIndexed> save;
            try
            {
                // Off the test thread: the driver waits out SQLITE_BUSY synchronously, and only this thread can let go.
                save = Task.Run(async () =>
                {
                    using (EntityContext.Partition(partition))
                        return await new RaceIndexed { Id = "raced", Code = "x" }.Save(ct);
                }, ct);

                // No signal leaves SQLite's busy wait, so a bounded grace lets provisioning reach the lock.
                await Task.WhenAny(save, Task.Delay(TimeSpan.FromMilliseconds(500), ct));
                save.IsCompleted.Should().BeFalse(
                    "the save provisions the partition's index and writes its row, and both wait on the held write lock");

                using (var create = holder.CreateCommand())
                {
                    create.Transaction = hold;
                    create.CommandText = createIndex;
                    create.ExecuteNonQuery();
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
                "Koan must find the index the other replica created; before the fix the inspection ran outside the " +
                "write lock and CREATE INDEX failed with 'already exists'");

            using (var connection = Raw(target))
            {
                using (var count = connection.CreateCommand())
                {
                    count.CommandText = "SELECT COUNT(1) FROM sqlite_master WHERE type = 'index' AND name = @name";
                    count.Parameters.AddWithValue("@name", index);
                    ((long)count.ExecuteScalar()!).Should().Be(1, "one replica's index, not two attempts at it");
                }
                using (var rows = connection.CreateCommand())
                {
                    rows.CommandText = $"SELECT COUNT(1) FROM \"{table.Replace("\"", "\"\"")}\"";
                    ((long)rows.ExecuteScalar()!).Should().Be(1, "the raced save wrote its one row");
                }
            }
        }
        finally
        {
            Delete(reference);
            Delete(target);
        }
    }
}
