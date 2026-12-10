using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Sources;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Koan.Testing.Shared;

namespace Koan.Data.Connector.Sqlite.Tests.Specs.Columns;

/// <summary>
/// DATA-0183 (T3b): an <see cref="EntityRowConverter{TEntity}"/> declared with <c>[RowConverter&lt;T&gt;]</c> over a SQLite
/// table a foreign writer owns. <c>first_name</c>/<c>last_name</c> combine into <c>FullName</c> on read and split on write
/// (raw read-back); an unmapped column survives <c>Save</c>; a filter or sort on the claimed property refuses F6 before
/// any row is read; a projection of the claimed property goes through the converter.
/// </summary>
public sealed class SqliteRowConverterSpec
{
    private const string SourceName = "Converter";
    private const string PeopleTable = "people";
    private const string BadgesTable = "badges";

    // A token no stack frame, type name, code or message template can contain by accident.
    private const string DistinctiveToken = "QZX9";

    [Fact]
    public async Task Converter_combines_columns_on_read_splits_them_on_write_and_preserves_unmapped_columns()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-converter-rw-{Guid.CreateVersion7():n}.db");
        var cs = $"Data Source={dbPath};Pooling=False";
        try
        {
            await SeedPeople(cs);

            await using var host = await StartHost(cs);
            using var scope = host.Enter();

            // 1. Read: the converter combines the declared read columns into the claimed property.
            var ada = (await Person.Get("p1"))!;
            ada.FullName.Should().Be("Ada Lovelace");
            ada.Email.Should().Be("ada@example.test");
            (await Person.Get("p2"))!.FullName.Should().Be("Grace Hopper");

            var report = await Person.Schema.Investigate();
            report.Properties.Should().Contain(p =>
                p.Property == nameof(Person.FullName) && p.State == SchemaBindingState.Converted);

            // 2. Update: the converter splits the claimed property; the unmapped column survives.
            ada.FullName = "Augusta Ada King";
            await ada.Save();

            var updated = await ReadRaw(cs, "p1");
            updated.FirstName.Should().Be("Augusta");
            updated.LastName.Should().Be("Ada King");
            updated.Email.Should().Be("ada@example.test");
            updated.LegacyNote.Should().Be("keep-me", "Koan never writes a column it does not map");

            // 3. Insert: the converter writes every declared column.
            await new Person { Id = "p3", FullName = "Barbara Liskov", Email = "barbara@example.test" }.Save();

            var inserted = await ReadRaw(cs, "p3");
            inserted.FirstName.Should().Be("Barbara");
            inserted.LastName.Should().Be("Liskov");
            inserted.Email.Should().Be("barbara@example.test");
            inserted.LegacyNote.Should().BeNull();

            // 4. What Koan wrote reads back through the converter.
            (await Person.Get("p1"))!.FullName.Should().Be("Augusta Ada King");
            (await Person.Get("p3"))!.FullName.Should().Be("Barbara Liskov");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            KoanTestFolder.DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task Filter_and_sort_on_a_claimed_property_refuse_F6_without_reading_and_projection_goes_through_the_converter()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-converter-q-{Guid.CreateVersion7():n}.db");
        var cs = $"Data Source={dbPath};Pooling=False";
        try
        {
            await SeedPeople(cs);

            await using var host = await StartHost(cs);
            using var scope = host.Enter();

            // Bind the plan first, so the counts below see only the refused queries.
            (await Person.Get("p1"))!.FullName.Should().Be("Ada Lovelace");

            var readsBefore = PersonRow.ReadCount;
            var fallbacksBefore = PushdownGuard.Fallbacks(host.Services);

            // 1. Filter on the claimed property: F6 before SQL.
            await FluentActions.Invoking(() => Person.Where(p => p.FullName == "Ada Lovelace").ToList())
                .Should().ThrowAsync<NotSupportedException>()
                .WithMessage($"{SchemaInvestigationCodes.ConverterClaimedQuery}:*FullName*");

            // 2. Sort on the claimed property: F6 before SQL.
            await FluentActions.Invoking(() => Person.All(sort => sort.OrderBy(p => p.FullName)))
                .Should().ThrowAsync<NotSupportedException>()
                .WithMessage($"{SchemaInvestigationCodes.ConverterClaimedQuery}:*FullName*");

            // No row was read to answer either query, and nothing was finished in memory.
            PersonRow.ReadCount.Should().Be(readsBefore, "Koan never loads the table to answer a refused query");
            PushdownGuard.Fallbacks(host.Services).Should().BeEquivalentTo(fallbacksBefore);

            // 3. A declared column still filters in the store.
            await PushdownGuard.NothingFallsBack(host.Services, "filter on a declared column beside a converter", async () =>
                (await Person.Where(p => p.Email == "grace@example.test")).Select(p => p.FullName)
                    .Should().Equal("Grace Hopper"));

            // 4. Projection of the claimed property goes through the converter.
            var names = await Person.Select(p => p.FullName).ToList();
            names.Should().BeEquivalentTo(["Ada Lovelace", "Grace Hopper"]);
            PersonRow.ReadCount.Should().BeGreaterThan(readsBefore);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            KoanTestFolder.DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public async Task A_converter_that_fails_on_a_stored_value_throws_a_redacted_StoredValueException()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-converter-redact-{Guid.CreateVersion7():n}.db");
        var cs = $"Data Source={dbPath};Pooling=False";
        try
        {
            await Execute(cs, $"""
                CREATE TABLE {BadgesTable} (
                    id TEXT NOT NULL PRIMARY KEY,
                    level_code TEXT NOT NULL,
                    label TEXT NOT NULL
                );
                INSERT INTO {BadgesTable} (id, level_code, label) VALUES
                    ('b1', '7', 'gold'),
                    ('b2', '{DistinctiveToken}', 'broken');
                """);

            await using var host = await StartHost(cs);
            using var scope = host.Enter();

            (await Badge.Get("b1"))!.Level.Should().Be(7);

            // int.Parse quotes its input; the converter's failure reaches the caller without it.
            var error = (await FluentActions.Invoking(() => Badge.Get("b2"))
                .Should().ThrowAsync<StoredValueException>()).Which;
            error.Code.Should().Be(SchemaInvestigationCodes.StoredValueUnrecognized);
            error.RowKey.Should().Be("b2");
            error.Column.Should().Be("level_code");
            error.Message.Should().Contain("row b2").And.NotContain(DistinctiveToken);
            error.InnerException.Should().BeNull("the converter's own exception can quote the stored value");
            error.ToString().Should().NotContain(DistinctiveToken);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            KoanTestFolder.DeleteDatabase(dbPath);
        }
    }

    private static Task SeedPeople(string connectionString) => Execute(connectionString, $"""
        CREATE TABLE {PeopleTable} (
            id TEXT NOT NULL PRIMARY KEY,
            first_name TEXT NOT NULL,
            last_name TEXT NOT NULL,
            email TEXT NOT NULL,
            legacy_note TEXT NULL
        );
        INSERT INTO {PeopleTable} (id, first_name, last_name, email, legacy_note) VALUES
            ('p1', 'Ada', 'Lovelace', 'ada@example.test', 'keep-me'),
            ('p2', 'Grace', 'Hopper', 'grace@example.test', NULL);
        """);

    private static Task<IntegrationHost> StartHost(string connectionString) =>
        KoanIntegrationHost.Configure()
            .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Environment"] = "Test",
                [$"Koan:Data:Sources:{SourceName}:Adapter"] = "sqlite",
                [$"Koan:Data:Sources:{SourceName}:ConnectionString"] = connectionString,
                [$"Koan:Data:Sources:{SourceName}:StorageLifecycle"] = StorageLifecycle.External.ToString(),
                [$"Koan:Data:Sources:{SourceName}:Access"] = DataSourceAccess.ReadWrite.ToString()
            })
            .ConfigureServices(services => services.AddKoan())
            .Start(TestContext.Current.CancellationToken);

    private static async Task Execute(string connectionString, string sql)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<RawPerson> ReadRaw(string connectionString, string id)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"SELECT typeof(first_name), first_name, last_name, email, legacy_note FROM {PeopleTable} WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        await using var reader = await cmd.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        (await reader.ReadAsync(TestContext.Current.CancellationToken)).Should().BeTrue($"row {id} exists");
        reader.GetString(0).Should().Be("text");
        return new RawPerson(
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4));
    }

    private sealed record RawPerson(string FirstName, string LastName, string Email, string? LegacyNote);

    [DataSource(SourceName)]
    [Storage(Name = PeopleTable, Layout = StorageLayout.Columns)]
    [RowConverter<PersonRow>]
    private sealed class Person : Entity
    {
        public string FullName { get; set; } = "";
        public string Email { get; set; } = "";
    }

    [DataSource(SourceName)]
    [Storage(Name = BadgesTable, Layout = StorageLayout.Columns)]
    [RowConverter<BadgeRow>]
    private sealed class Badge : Entity
    {
        public int Level { get; set; }
        public string Label { get; set; } = "";
    }

    private sealed class BadgeRow : EntityRowConverter<Badge>, IRowConverterColumns
    {
        public static IReadOnlyList<string> ReadColumns { get; } = ["level_code"];
        public static IReadOnlyList<string> WriteColumns { get; } = ["level_code"];
        public static IReadOnlyList<string> ClaimedProperties { get; } = [nameof(Badge.Level)];

        public override void Read(IReadOnlyDictionary<string, object?> row, Badge entity) =>
            entity.Level = int.Parse((string)row["level_code"]!, System.Globalization.CultureInfo.InvariantCulture);

        public override void Write(Badge entity, IDictionary<string, object?> row) =>
            row["level_code"] = entity.Level.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private sealed class PersonRow : EntityRowConverter<Person>, IRowConverterColumns
    {
        private static int _reads;

        // Test instrumentation only: proves a refused query reads no row. The converter itself stays stateless.
        public static int ReadCount => Volatile.Read(ref _reads);

        public static IReadOnlyList<string> ReadColumns { get; } = ["first_name", "last_name"];
        public static IReadOnlyList<string> WriteColumns { get; } = ["first_name", "last_name"];
        public static IReadOnlyList<string> ClaimedProperties { get; } = [nameof(Person.FullName)];

        public override void Read(IReadOnlyDictionary<string, object?> row, Person entity)
        {
            Interlocked.Increment(ref _reads);
            entity.FullName = $"{row["first_name"]} {row["last_name"]}".Trim();
        }

        public override void Write(Person entity, IDictionary<string, object?> row)
        {
            var parts = entity.FullName.Split(' ', 2);
            row["first_name"] = parts[0];
            row["last_name"] = parts.Length > 1 ? parts[1] : "";
        }
    }
}
