using Koan.Data.Abstractions.Capabilities;
using System.ComponentModel.DataAnnotations.Schema;
using Koan.Core;
using Koan.Core.Diagnostics;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Sources;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Sorting;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Koan.Testing.Shared;

namespace Koan.Data.Connector.Sqlite.Tests.Specs.Columns;

/// <summary>
/// End-to-end SQLite Columns brownfield contract (DATA-0183): EF-form raw seed (TEXT decimal, DateTime,
/// DateTimeOffset, upper-case Guid, INTEGER bool/enum, trigger, <c>[Column]</c>, <c>[RenamedFrom]</c>,
/// <c>[Version]</c>, fold), pushdown receipts, raw write verification, trigger-firing <c>RemoveAll()</c> vs
/// W5 <c>RemoveAll(Fast)</c>, F1/F3 refusals, and runtime facts.
/// </summary>
public sealed class SqliteColumnsBrownfieldSpec
{
    private const string TableName = "ef_customers";

    [Fact]
    public async Task EF_seed_hydrates_pushes_down_writes_raw_forms_and_records_facts()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-brownfield-{Guid.CreateVersion7():n}.db");
        var connectionString = $"Data Source={dbPath};Pooling=False";
        try
        {
            await SeedEfDatabase(connectionString);

            await using var host = await StartHost(connectionString);
            using var scope = host.Enter();

            var refGuid = Guid.Parse("A1B2C3D4-E5F6-4789-ABCD-0123456789EF");
            var createdUtc = new DateTime(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc);
            var seenAt = new DateTimeOffset(2026, 3, 2, 14, 30, 0, TimeSpan.FromHours(2));

            // 1. Get hydrates every EF-form column to exact CLR literals.
            var loaded = await EfCustomer.Get("c1");
            loaded.Should().NotBeNull();
            loaded!.DisplayName.Should().Be("Ada Lovelace");
            loaded.Balance.Should().Be(1234.56m);
            loaded.CreatedUtc.ToUniversalTime().Should().Be(createdUtc);
            loaded.SeenAt.Should().Be(seenAt);
            loaded.ExternalRef.Should().Be(refGuid);
            loaded.AccountCode.Should().Be("ACC-001");
            loaded.Tier.Should().Be(AccountTier.Enterprise);
            loaded.IsActive.Should().BeTrue();
            loaded.RowVersion.Should().Be(1L);
            loaded.Tags.Should().Equal("vip", "legacy");

            // 2. Pushdown receipts: pushable predicates and sorts execute in SQLite with zero fallback.
            await PushdownGuard.NothingFallsBack(host.Services, "brownfield pushable queries", async () =>
            {
                (await EfCustomer.Where(c => c.DisplayName == "Ada Lovelace")).Should().ContainSingle();
                (await EfCustomer.Where(c => c.Tier == AccountTier.Enterprise)).Should().ContainSingle();
                (await EfCustomer.Where(c => c.IsActive)).Should().ContainSingle();
                (await EfCustomer.Where(c => c.Balance == 1234.56m)).Should().ContainSingle();
                (await EfCustomer.Where(c => c.ExternalRef == refGuid)).Should().ContainSingle();
                (await EfCustomer.Where(c => c.Tags.Contains("vip"))).Should().ContainSingle();
            });

            var queryRepo = (IQueryRepository<EfCustomer, string>)host.Services
                .GetRequiredService<IDataService>()
                .GetRepository<EfCustomer, string>();
            var pagedQuery = QueryDefinition.All
                .WithSort<EfCustomer>(s => s.OrderBy(c => c.DisplayName).ThenBy(c => c.Id))
                .WithPagination(1, 2);
            var paged = await queryRepo.Query(pagedQuery);
            paged.WindowApplied.Should().BeTrue();
            DataCapabilities.For(queryRepo).Window.Judges(pagedQuery.Sort).Should().BeTrue("the store declares it judges this order's window, so it orders and takes the page itself");

            // 3. Save / Insert write native raw forms (INTEGER enum & bool, TEXT decimal/Guid/JSON).
            var secondGuid = Guid.Parse("11112222-3333-4444-8555-666677778888");
            var inserted = new EfCustomer
            {
                Id = "c2",
                DisplayName = "Grace Hopper",
                Balance = 99.95m,
                CreatedUtc = createdUtc.AddDays(1),
                SeenAt = seenAt.AddDays(1),
                ExternalRef = secondGuid,
                AccountCode = "ACC-002",
                Tier = AccountTier.Pro,
                IsActive = false,
                Tags = ["compiler"]
            };
            var insertResult = await EfCustomer.Insert(inserted);
            insertResult.Outcome.Should().Be(MutationOutcome.Inserted);

            await using (var raw = new SqliteConnection(connectionString))
            {
                await raw.OpenAsync(TestContext.Current.CancellationToken);
                await using var cmd = raw.CreateCommand();
                cmd.CommandText = $"SELECT typeof(tier), tier, typeof(is_active), is_active, typeof(external_ref), external_ref FROM {TableName} WHERE id = 'c2'";
                await using var reader = await cmd.ExecuteReaderAsync(TestContext.Current.CancellationToken);
                (await reader.ReadAsync(TestContext.Current.CancellationToken)).Should().BeTrue();
                reader.GetString(0).Should().Be("integer");
                reader.GetInt64(1).Should().Be((long)AccountTier.Pro);
                reader.GetString(2).Should().Be("integer");
                reader.GetInt64(3).Should().Be(0L);
                reader.GetString(4).Should().Be("text");
                Guid.Parse(reader.GetString(5)).Should().Be(secondGuid);
            }

            // 4. [Version] CAS: stale version fails concurrency without overwriting.
            var copyA = (await EfCustomer.Get("c1"))!;
            var copyB = (await EfCustomer.Get("c1"))!;
            copyA.DisplayName = "Ada King";
            await copyA.Save();
            copyB.DisplayName = "Stale Ada";
            await FluentActions.Invoking(() => copyB.Save())
                .Should().ThrowAsync<Refusal>()
                .Where(ex => ex.Reason.Kind == ReasonKind.Conflict && ex.Reason.Word == "concurrency");
            (await EfCustomer.Get("c1"))!.DisplayName.Should().Be("Ada King");

            // 5. Refusals F1 (filter) and F3 (aggregate) throw NotSupportedException before SQL.
            await FluentActions.Invoking(() => EfCustomer.Where(c => c.Balance > 10m).ToList())
                .Should().ThrowAsync<NotSupportedException>()
                .WithMessage($"{SchemaInvestigationCodes.FilterUnsupported}:*Balance*");

            await FluentActions.Invoking(() => EfCustomer.Where(c => c.SeenAt == seenAt).ToList())
                .Should().ThrowAsync<NotSupportedException>()
                .WithMessage($"{SchemaInvestigationCodes.FilterUnsupported}:*SeenAt*");

            await FluentActions.Invoking(() => EfCustomer.Sum(c => c.Balance))
                .Should().ThrowAsync<NotSupportedException>()
                .WithMessage($"{SchemaInvestigationCodes.AggregateUnsupported}:*Balance*");

            await FluentActions.Invoking(() => EfCustomer.Min(c => c.ExternalRef))
                .Should().ThrowAsync<NotSupportedException>()
                .WithMessage($"{SchemaInvestigationCodes.AggregateUnsupported}:*ExternalRef*");

            // 6. Facts: layout election + schema columns fact recorded.
            var facts = host.Services.GetRequiredService<IKoanRuntimeFacts>().Current.Facts;
            facts.Should().Contain(f =>
                f.Code == StoragePolicyCodes.LayoutFact &&
                f.Subject == $"storage:{typeof(EfCustomer).FullName}@Legacy" &&
                f.State == KoanFactState.Selected &&
                f.ReasonCode == StoragePolicyCodes.LayoutEntityColumns);
            facts.Should().Contain(f =>
                f.Code == SchemaInvestigationCodes.Columns &&
                f.Subject == $"schema:{typeof(EfCustomer).FullName}@Legacy" &&
                f.Kind == KoanFactKind.Capability &&
                f.State == KoanFactState.Degraded &&
                f.ReasonCode == SchemaInvestigationCodes.Reasons.ColumnsBindingDegraded);

            // 7. RemoveAll(Fast) refuses W5 on Managed Columns (External rejects SchemaOrAdmin first); RemoveAll() deletes row-by-row and fires the SQLite trigger.
            await FluentActions.Invoking(() => EfCustomer.RemoveAll(RemoveStrategy.Fast))
                .Should().ThrowAsync<DataSourcePolicyException>();

            await FluentActions.Invoking(() => ManagedEfCustomer.RemoveAll(RemoveStrategy.Fast))
                .Should().ThrowAsync<NotSupportedException>()
                .WithMessage($"{SchemaInvestigationCodes.FastRemoveRefused}:*");

            var removed = await EfCustomer.RemoveAll();
            removed.Should().Be(2);
            (await ScalarLong(connectionString, "SELECT COUNT(*) FROM ef_delete_audit")).Should().Be(2);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            KoanTestFolder.DeleteDatabase(dbPath);
        }
    }

    private static async Task SeedEfDatabase(string connectionString)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            CREATE TABLE {TableName} (
                id TEXT NOT NULL PRIMARY KEY,
                display_name TEXT NOT NULL,
                bal_amt TEXT NOT NULL,
                created_utc TEXT NOT NULL,
                seen_at TEXT NOT NULL,
                external_ref TEXT NOT NULL,
                old_code TEXT NOT NULL,
                tier INTEGER NOT NULL,
                is_active INTEGER NOT NULL,
                row_version INTEGER NOT NULL,
                tags TEXT NOT NULL
            );
            CREATE TABLE ef_delete_audit (
                deleted_id TEXT NOT NULL
            );
            CREATE TRIGGER tr_ef_customers_delete AFTER DELETE ON {TableName}
            BEGIN
                INSERT INTO ef_delete_audit(deleted_id) VALUES (OLD.id);
            END;
            INSERT INTO {TableName}
                (id, display_name, bal_amt, created_utc, seen_at, external_ref, old_code, tier, is_active, row_version, tags)
            VALUES
                ('c1', 'Ada Lovelace', '1234.56', '2026-03-01T10:00:00.0000000Z', '2026-03-02T14:30:00.0000000+02:00',
                 'A1B2C3D4-E5F6-4789-ABCD-0123456789EF', 'ACC-001', 2, 1, 1, '["vip","legacy"]');
            """;
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private static Task<IntegrationHost> StartHost(string connectionString) =>
        KoanIntegrationHost.Configure()
            .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Environment"] = "Test",
                ["Koan:Data:Sources:Legacy:Adapter"] = "sqlite",
                ["Koan:Data:Sources:Legacy:ConnectionString"] = connectionString,
                ["Koan:Data:Sources:Legacy:StorageLifecycle"] = StorageLifecycle.External.ToString(),
                ["Koan:Data:Sources:Legacy:Access"] = DataSourceAccess.ReadWrite.ToString(),
                ["Koan:Data:Sources:LegacyManaged:Adapter"] = "sqlite",
                ["Koan:Data:Sources:LegacyManaged:ConnectionString"] = connectionString,
                ["Koan:Data:Sources:LegacyManaged:StorageLifecycle"] = StorageLifecycle.Managed.ToString(),
                ["Koan:Data:Sources:LegacyManaged:Access"] = DataSourceAccess.ReadWrite.ToString()
            })
            .ConfigureServices(services => services.AddKoan())
            .Start(TestContext.Current.CancellationToken);

    private static async Task<long> ScalarLong(string connectionString, string sql)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(TestContext.Current.CancellationToken));
    }

    private enum AccountTier { Free = 0, Pro = 1, Enterprise = 2 }

    [DataSource("Legacy")]
    [Storage(Name = TableName, Layout = StorageLayout.Columns)]
    private sealed class EfCustomer : Entity
    {
        public string DisplayName { get; set; } = "";

        [Column("bal_amt")]
        public decimal Balance { get; set; }

        public DateTime CreatedUtc { get; set; }
        public DateTimeOffset SeenAt { get; set; }
        public Guid ExternalRef { get; set; }

        [RenamedFrom("old_code")]
        public string AccountCode { get; set; } = "";

        public AccountTier Tier { get; set; }
        public bool IsActive { get; set; }

        [Version]
        public long RowVersion { get; set; }

        public List<string> Tags { get; set; } = [];
    }

    [DataSource("LegacyManaged")]
    [Storage(Name = TableName, Layout = StorageLayout.Columns)]
    private sealed class ManagedEfCustomer : Entity
    {
        public string DisplayName { get; set; } = "";

        [Column("bal_amt")]
        public decimal Balance { get; set; }

        public DateTime CreatedUtc { get; set; }
        public DateTimeOffset SeenAt { get; set; }
        public Guid ExternalRef { get; set; }

        [RenamedFrom("old_code")]
        public string AccountCode { get; set; } = "";

        public AccountTier Tier { get; set; }
        public bool IsActive { get; set; }

        [Version]
        public long RowVersion { get; set; }

        public List<string> Tags { get; set; } = [];
    }
}
