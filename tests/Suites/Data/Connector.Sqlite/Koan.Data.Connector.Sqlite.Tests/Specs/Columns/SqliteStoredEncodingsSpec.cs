using Koan.Data.Abstractions.Capabilities;
using System.ComponentModel.DataAnnotations.Schema;
using System.Globalization;
using Koan.Core;
using Koan.Core.Diagnostics;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Sources;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Data.Core.Sorting;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.Sqlite.Tests.Specs.Columns;

/// <summary>
/// DATA-0183 (T3b): declared <c>[Stored(...)]</c> encodings over a SQLite table a foreign writer owns. Raw seeds in the
/// foreign writer's form (<c>'Y'/'N'</c>, <c>'20240301'</c>, epoch milliseconds, enum codes <c>'A'/'S'</c>, a <c>''</c> null
/// sentinel, <c>CHAR(10)</c> padding, a <c>Europe/Paris</c> wall time in an untyped column) hydrate to their literals and
/// are written back in the raw form; an order-preserving <c>Format</c> and a Y/N equality push down; an unrecognized
/// token decodes to the declared <c>Fallback</c>, and without one throws a <see cref="StoredValueException"/> whose
/// message, inner chain, stack and the recorded facts never carry the stored value.
/// </summary>
public sealed class SqliteStoredEncodingsSpec
{
    private const string SourceName = "Stored";
    private const string AccountsTable = "legacy_accounts";
    private const string FlagsTable = "legacy_flags";
    private const string ParisZone = "Europe/Paris";

    // A token no stack frame, type name, code or message template can contain by accident.
    private const string DistinctiveToken = "QZX9";

    private static readonly string[] StoredZoneTextForms = ["yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-ddTHH:mm:ss.FFFFFFF"];

    private static readonly DateTimeOffset LoginA1 = new(2024, 3, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LoginA2 = new(2024, 1, 15, 18, 45, 30, 250, TimeSpan.Zero);
    private static readonly DateTimeOffset LoginA3 = new(2024, 11, 20, 7, 5, 0, TimeSpan.Zero);

    [Fact]
    public async Task Raw_seed_hydrates_to_literals_pushes_down_falls_back_and_writes_raw_forms()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-stored-{Guid.CreateVersion7():n}.db");
        var cs = $"Data Source={dbPath};Pooling=False";
        try
        {
            await Execute(cs, $"""
                CREATE TABLE {AccountsTable} (
                    id TEXT NOT NULL PRIMARY KEY,
                    active TEXT NOT NULL,
                    opened_on TEXT NOT NULL,
                    last_login_ms INTEGER NOT NULL,
                    status_code TEXT NOT NULL,
                    nickname TEXT NOT NULL,
                    branch_code CHAR(10) NOT NULL,
                    opened_at
                );
                INSERT INTO {AccountsTable} (id, active, opened_on, last_login_ms, status_code, nickname, branch_code, opened_at) VALUES
                    ('a1', 'Y', '20240301', {LoginA1.ToUnixTimeMilliseconds()}, 'A', 'Ada', 'PAR01     ', '2024-01-15 09:30:00'),
                    ('a2', 'N', '20240115', {LoginA2.ToUnixTimeMilliseconds()}, 'S', '', 'LYO02     ', '2024-07-15 09:30:00'),
                    ('a3', 'y', '20241120', {LoginA3.ToUnixTimeMilliseconds()}, 'A', 'Lin', 'NCE03     ', '2024-12-01 08:00:00');
                """);

            await using var host = await StartHost(cs);
            using var scope = host.Enter();

            // 1. Each foreign raw form hydrates to its literal.
            var a1 = (await LegacyAccount.Get("a1"))!;
            a1.Active.Should().BeTrue();
            a1.Opened.Should().Be(new DateOnly(2024, 3, 1));
            a1.LastLogin.Should().Be(LoginA1);
            a1.Status.Should().Be(AccountStatus.Active);
            a1.Nickname.Should().Be("Ada");
            a1.BranchCode.Should().Be("PAR01", "the CHAR(10) pad is not part of the value");
            a1.OpenedAt.Should().Be(new DateTimeOffset(2024, 1, 15, 9, 30, 0, TimeSpan.FromHours(1)));
            a1.OpenedAt.Offset.Should().Be(TimeSpan.FromHours(1), "Paris is on standard time in January");

            var a2 = (await LegacyAccount.Get("a2"))!;
            a2.Active.Should().BeFalse();
            a2.Opened.Should().Be(new DateOnly(2024, 1, 15));
            a2.LastLogin.Should().Be(LoginA2);
            a2.Status.Should().Be(AccountStatus.Suspended);
            a2.Nickname.Should().BeNull("'' is the declared null sentinel");
            a2.BranchCode.Should().Be("LYO02");
            a2.OpenedAt.Should().Be(new DateTimeOffset(2024, 7, 15, 9, 30, 0, TimeSpan.FromHours(2)));
            a2.OpenedAt.Offset.Should().Be(TimeSpan.FromHours(2), "Paris is on summer time in July");

            // 2. 'y' is no declared token: it decodes to the declared Fallback ("N").
            var a3 = (await LegacyAccount.Get("a3"))!;
            a3.Active.Should().BeFalse("'y' is not a declared token and Fallback = \"N\"");
            a3.Opened.Should().Be(new DateOnly(2024, 11, 20));
            a3.OpenedAt.Should().Be(new DateTimeOffset(2024, 12, 1, 8, 0, 0, TimeSpan.FromHours(1)));

            // 3. The order-preserving Format (yyyyMMdd) and the Y/N pair push down to SQLite.
            var cutoff = new DateOnly(2024, 2, 1);
            await PushdownGuard.NothingFallsBack(host.Services, "[Stored] encodings pushdown", async () =>
            {
                (await LegacyAccount.Where(a => a.Opened > cutoff)).Select(a => a.Id)
                    .Should().BeEquivalentTo(["a1", "a3"]);
                (await LegacyAccount.Where(a => a.Active == true)).Select(a => a.Id)
                    .Should().Equal("a1");
            });

            var queryRepo = (IQueryRepository<LegacyAccount, string>)host.Services
                .GetRequiredService<IDataService>()
                .GetRepository<LegacyAccount, string>();
            var byOpened = QueryDefinition.All
                .WithSort<LegacyAccount>(s => s.OrderBy(a => a.Opened))
                .WithPagination(1, 2);
            var page = await queryRepo.Query(byOpened);
            page.WindowApplied.Should().BeTrue();
            DataCapabilities.For(queryRepo).Window.Judges(byOpened.Sort).Should().BeTrue("yyyyMMdd text orders like the date it encodes");
            page.Items.Select(a => a.Id).Should().Equal("a2", "a1");

            // Min/Max ride on order and decode the stored scalar through the declared codec, not a generic conversion.
            (await LegacyAccount.Max(a => a.Opened)).Should().Be(new DateOnly(2024, 11, 20));
            (await LegacyAccount.Min(a => a.Opened)).Should().Be(new DateOnly(2024, 1, 15));
            (await LegacyAccount.Max(a => a.LastLogin)).Should().Be(LoginA3);
            (await LegacyAccount.Min(a => a.LastLogin)).Should().Be(LoginA2);

            // 4. Koan writes each raw form back: an update and an insert.
            a1.Active = false;
            await a1.Save();
            (await ScalarString(cs, $"SELECT active FROM {AccountsTable} WHERE id = 'a1'")).Should().Be("N");

            var loginA4 = new DateTimeOffset(2024, 5, 5, 6, 7, 8, 123, TimeSpan.Zero);
            await new LegacyAccount
            {
                Id = "a4",
                Active = true,
                Opened = new DateOnly(2024, 5, 5),
                LastLogin = loginA4,
                Status = AccountStatus.Suspended,
                Nickname = null,
                BranchCode = "BOR04",
                OpenedAt = new DateTimeOffset(2024, 7, 20, 8, 0, 0, TimeSpan.Zero)
            }.Save();

            await using (var raw = new SqliteConnection(cs))
            {
                await raw.OpenAsync(TestContext.Current.CancellationToken);
                await using var cmd = raw.CreateCommand();
                cmd.CommandText = $"""
                    SELECT typeof(active), active, typeof(opened_on), opened_on, typeof(last_login_ms), last_login_ms,
                           typeof(status_code), status_code, typeof(nickname), nickname, typeof(branch_code), branch_code,
                           typeof(opened_at), opened_at
                    FROM {AccountsTable} WHERE id = 'a4'
                    """;
                await using var reader = await cmd.ExecuteReaderAsync(TestContext.Current.CancellationToken);
                (await reader.ReadAsync(TestContext.Current.CancellationToken)).Should().BeTrue();
                reader.GetString(0).Should().Be("text");
                reader.GetString(1).Should().Be("Y");
                reader.GetString(2).Should().Be("text");
                reader.GetString(3).Should().Be("20240505");
                reader.GetString(4).Should().Be("integer");
                reader.GetInt64(5).Should().Be(loginA4.ToUnixTimeMilliseconds());
                reader.GetString(6).Should().Be("text");
                reader.GetString(7).Should().Be("S");
                reader.GetString(8).Should().Be("text", "null is written as the declared sentinel, never as NULL");
                reader.GetString(9).Should().BeEmpty();
                reader.GetString(10).Should().Be("text");
                reader.GetString(11).TrimEnd().Should().Be("BOR04");
                reader.GetString(12).Should().Be("text");
                var wall = reader.GetString(13);
                wall.Should().NotContain("+").And.NotContain("Z", "the column holds a naive Paris wall time, no offset");
                DateTime.ParseExact(wall, StoredZoneTextForms, CultureInfo.InvariantCulture, DateTimeStyles.None)
                    .Should().Be(new DateTime(2024, 7, 20, 10, 0, 0), "08:00Z in July is 10:00 in Paris");
            }

            // 5. The raw forms Koan wrote read back to the same literals.
            var a4 = (await LegacyAccount.Get("a4"))!;
            a4.Active.Should().BeTrue();
            a4.Opened.Should().Be(new DateOnly(2024, 5, 5));
            a4.LastLogin.Should().Be(loginA4);
            a4.Status.Should().Be(AccountStatus.Suspended);
            a4.Nickname.Should().BeNull();
            a4.BranchCode.Should().Be("BOR04");
            a4.OpenedAt.Should().Be(new DateTimeOffset(2024, 7, 20, 10, 0, 0, TimeSpan.FromHours(2)));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    [Fact]
    public async Task Naive_wall_time_in_an_untyped_column_hydrates_with_the_Paris_offset()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-stored-zone-{Guid.CreateVersion7():n}.db");
        var cs = $"Data Source={dbPath};Pooling=False";
        try
        {
            await Execute(cs, $"""
                CREATE TABLE {AccountsTable} (
                    id TEXT NOT NULL PRIMARY KEY,
                    active TEXT NOT NULL,
                    opened_on TEXT NOT NULL,
                    last_login_ms INTEGER NOT NULL,
                    status_code TEXT NOT NULL,
                    nickname TEXT NOT NULL,
                    branch_code CHAR(10) NOT NULL,
                    opened_at
                );
                INSERT INTO {AccountsTable} (id, active, opened_on, last_login_ms, status_code, nickname, branch_code, opened_at) VALUES
                    ('w1', 'Y', '20240210', 0, 'A', '', 'W1        ', '2024-02-10 23:15:00'),
                    ('s1', 'N', '20240810', 0, 'S', '', 'S1        ', '2024-08-10 23:15:00');
                """);

            await using var host = await StartHost(cs);
            using var scope = host.Enter();

            var report = await LegacyAccount.Schema.Investigate();
            report.Columns.Single(c => c.Name == "opened_at").Family
                .Should().Be("Unknown", "the column is declared without a type");

            var winter = (await LegacyAccount.Get("w1"))!;
            winter.OpenedAt.Offset.Should().Be(TimeSpan.FromHours(1));
            winter.OpenedAt.UtcDateTime.Should().Be(new DateTime(2024, 2, 10, 22, 15, 0, DateTimeKind.Utc));

            var summer = (await LegacyAccount.Get("s1"))!;
            summer.OpenedAt.Offset.Should().Be(TimeSpan.FromHours(2));
            summer.OpenedAt.UtcDateTime.Should().Be(new DateTime(2024, 8, 10, 21, 15, 0, DateTimeKind.Utc));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    [Fact]
    public async Task The_first_read_of_a_fresh_host_never_orders_by_a_stored_form_that_does_not_keep_order()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-stored-first-{Guid.CreateVersion7():n}.db");
        var cs = $"Data Source={dbPath};Pooling=False";
        try
        {
            await Execute(cs, $"""
                CREATE TABLE {AccountsTable} (
                    id TEXT NOT NULL PRIMARY KEY,
                    active TEXT NOT NULL,
                    opened_on TEXT NOT NULL,
                    last_login_ms INTEGER NOT NULL,
                    status_code TEXT NOT NULL,
                    nickname TEXT NOT NULL,
                    branch_code CHAR(10) NOT NULL,
                    opened_at
                );
                INSERT INTO {AccountsTable} (id, active, opened_on, last_login_ms, status_code, nickname, branch_code, opened_at) VALUES
                    ('f1', 'Y', '20240301', 0, 'A', '', 'F1        ', '2024-08-10 23:15:00'),
                    ('f2', 'Y', '20240302', 0, 'A', '', 'F2        ', '2024-02-10 23:15:00'),
                    ('f3', 'Y', '20240303', 0, 'A', '', 'F3        ', '2024-05-10 23:15:00');
                """);

            await using var host = await StartHost(cs);
            using var scope = host.Enter();

            // The Paris wall time is stored as text whose order is not the instant's (Orderable = false). Before the table
            // is bound the store judges the order from its mapping; execution then checks the bound traits, so the first
            // read is refused loudly or ordered right, never ordered by the stored text and called applied (R93; RW4
            // binds before the first judgement and turns the refusal into the right order).
            var byOpenedAt = QueryDefinition.All
                .WithSort<LegacyAccount>(s => s.OrderBy(a => a.OpenedAt))
                .WithPagination(1, 10);
            var queryRepo = (IQueryRepository<LegacyAccount, string>)host.Services
                .GetRequiredService<IDataService>()
                .GetRepository<LegacyAccount, string>();
            IReadOnlyList<string>? first = null;
            var refusal = await Record.ExceptionAsync(async () =>
                first = (await queryRepo.Query(byOpenedAt)).Items.Select(a => a.Id).ToArray());
            if (refusal is null)
                first.Should().Equal(["f2", "f3", "f1"], "a first read that is answered is answered in the instant's order");

            DataCapabilities.For(queryRepo).Window.Judges(byOpenedAt.Sort)
                .Should().BeFalse("the bound column's stored form does not keep its order");
            (await queryRepo.Query(byOpenedAt)).Items.Select(a => a.Id)
                .Should().Equal(["f2", "f3", "f1"], "once bound, Koan orders what the store declines");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    [Fact]
    public async Task Unrecognized_token_without_fallback_throws_a_redacted_StoredValueException()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-stored-redact-{Guid.CreateVersion7():n}.db");
        var cs = $"Data Source={dbPath};Pooling=False";
        try
        {
            await Execute(cs, $"""
                CREATE TABLE {FlagsTable} (
                    id TEXT NOT NULL PRIMARY KEY,
                    verified TEXT NOT NULL
                );
                INSERT INTO {FlagsTable} (id, verified) VALUES
                    ('f1', 'Y'),
                    ('f2', 'Q'),
                    ('f3', '{DistinctiveToken}');
                """);

            await using var host = await StartHost(cs);
            using var scope = host.Enter();

            (await LegacyFlag.Get("f1"))!.Verified.Should().BeTrue();

            // 'Q': the message locates the row and column; only StoredValue holds the value.
            var q = (await FluentActions.Invoking(() => LegacyFlag.Get("f2"))
                .Should().ThrowAsync<StoredValueException>()).Which;
            q.Message.Should().StartWith($"{SchemaInvestigationCodes.StoredValueUnrecognized}:");
            q.Message.Should().Contain("row f2").And.Contain("column verified");
            q.Message.Should().NotContain("Q", "the stored value is never part of the message");
            q.RowKey.Should().Be("f2");
            q.Column.Should().Be("verified");
            q.StoredValue.Should().Be("Q");
            q.Code.Should().Be(SchemaInvestigationCodes.StoredValueUnrecognized);
            q.ToString().Should().NotContain("'Q'");
            q.InnerException.Should().BeOfType<MappingValueException>()
                .Which.InnerException.Should().BeNull("a driver or conversion failure below it can quote the stored text");

            // A distinctive token proves ToString() (message, inner chain and stack) never carries the value.
            var token = (await FluentActions.Invoking(() => LegacyFlag.Get("f3"))
                .Should().ThrowAsync<StoredValueException>()).Which;
            token.StoredValue.Should().Be(DistinctiveToken);
            token.Message.Should().Contain("row f3").And.Contain("column verified");
            token.ToString().Should().NotContain(DistinctiveToken);
            for (Exception? current = token; current is not null; current = current.InnerException)
            {
                current.Message.Should().NotContain(DistinctiveToken);
            }

            // A read across the table fails the same way.
            await FluentActions.Invoking(() => LegacyFlag.All())
                .Should().ThrowAsync<StoredValueException>();

            // No recorded fact carries the value.
            var facts = host.Services.GetRequiredService<IKoanRuntimeFacts>().Current.Facts;
            facts.Should().NotContain(f =>
                f.Subject.Contains(DistinctiveToken, StringComparison.Ordinal) ||
                f.Summary.Contains(DistinctiveToken, StringComparison.Ordinal) ||
                f.ReasonCode.Contains(DistinctiveToken, StringComparison.Ordinal) ||
                (f.Correction != null && f.Correction.Contains(DistinctiveToken, StringComparison.Ordinal)) ||
                f.CorrelationId.Contains(DistinctiveToken, StringComparison.Ordinal));
            facts.Should().NotContain(f =>
                f.Summary.Contains("'Q'", StringComparison.Ordinal) ||
                (f.Correction != null && f.Correction.Contains("'Q'", StringComparison.Ordinal)));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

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

    private static async Task<string?> ScalarString(string connectionString, string sql)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return (string?)await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken);
    }

    private enum AccountStatus
    {
        [StoredValue("A")] Active = 1,
        [StoredValue("S")] Suspended = 2
    }

    [DataSource(SourceName)]
    [Storage(Name = AccountsTable, Layout = StorageLayout.Columns)]
    private sealed class LegacyAccount : Entity
    {
        [Column("active"), Stored(True = "Y", False = "N", Fallback = "N")]
        public bool Active { get; set; }

        [Column("opened_on"), Stored(Format = "yyyyMMdd")]
        public DateOnly Opened { get; set; }

        [Column("last_login_ms"), Stored(Epoch = StoredEpoch.Milliseconds)]
        public DateTimeOffset LastLogin { get; set; }

        [Column("status_code"), Stored(EnumForm = StoredEnumForm.Code)]
        public AccountStatus Status { get; set; }

        [Column("nickname"), Stored(Null = "")]
        public string? Nickname { get; set; }

        [Column("branch_code"), Stored(Trim = true)]
        public string BranchCode { get; set; } = "";

        [Column("opened_at"), Stored(Zone = ParisZone)]
        public DateTimeOffset OpenedAt { get; set; }
    }

    [DataSource(SourceName)]
    [Storage(Name = FlagsTable, Layout = StorageLayout.Columns)]
    private sealed class LegacyFlag : Entity
    {
        [Column("verified"), Stored(True = "Y", False = "N")]
        public bool Verified { get; set; }
    }
}
