using System.ComponentModel.DataAnnotations.Schema;
using Koan.Core;
using Koan.Core.Composition;
using Koan.Data.Abstractions.Analytics;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Relational.Orchestration;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.Sqlite.Tests.Specs.Columns;

/// <summary>
/// Covers every Columns bind refusal B1 (missing table and missing file), B2-B6, B13-B17, B24, and operation
/// refusals F4 (ambient partition) and F5 (analytics), asserting entity, subject, and corrective keywords.
/// </summary>
public sealed class SqliteColumnsRefusalSpec : IDisposable
{
    public void Dispose() => ManagedFieldRegistry.Reset();

    [Fact]
    public async Task B1_missing_table_and_missing_database_file_refuse_without_creating_either()
    {
        var existingDb = Path.Combine(Path.GetTempPath(), $"koan-sqlite-b1-exist-{Guid.CreateVersion7():n}.db");
        var missingDb = Path.Combine(Path.GetTempPath(), $"koan-sqlite-b1-absent-{Guid.CreateVersion7():n}.db");
        try
        {
            await Execute($"Data Source={existingDb};Pooling=False", "CREATE TABLE other_table (id TEXT PRIMARY KEY);");

            await using var host = await KoanIntegrationHost.Configure()
                .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["Koan:Environment"] = "Test",
                    ["Koan:Data:Sources:Existing:Adapter"] = "sqlite",
                    ["Koan:Data:Sources:Existing:ConnectionString"] = $"Data Source={existingDb};Pooling=False",
                    ["Koan:Data:Sources:Existing:StorageLifecycle"] = StorageLifecycle.External.ToString(),
                    ["Koan:Data:Sources:MissingFile:Adapter"] = "sqlite",
                    ["Koan:Data:Sources:MissingFile:ConnectionString"] = $"Data Source={missingDb};Pooling=False",
                    ["Koan:Data:Sources:MissingFile:StorageLifecycle"] = StorageLifecycle.External.ToString()
                })
                .ConfigureServices(services => services.AddKoan())
                .StartAsync(TestContext.Current.CancellationToken);
            using var scope = host.Enter();

            var noTable = (await FluentActions.Invoking(() => MissingTableEntity.All())
                .Should().ThrowAsync<SchemaMismatchException>()).Which;
            AssertFinding(noTable, SchemaInvestigationCodes.TableAbsent, nameof(MissingTableEntity), "Existing", "Document");

            var noFile = (await FluentActions.Invoking(() => MissingFileEntity.All())
                .Should().ThrowAsync<SchemaMismatchException>()).Which;
            AssertFinding(noFile, SchemaInvestigationCodes.TableAbsent, nameof(MissingFileEntity), "MissingFile", "Document");
            File.Exists(missingDb).Should().BeFalse("Columns binding must never materialize an absent database file");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(existingDb)) File.Delete(existingDb);
            if (File.Exists(missingDb)) File.Delete(missingDb);
        }
    }

    [Fact]
    public async Task B2_to_B6_B13_to_B17_B24_and_F4_F5_refuse_with_entity_subject_and_correction()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-refusals-{Guid.CreateVersion7():n}.db");
        var cs = $"Data Source={dbPath};Pooling=False";
        try
        {
            await Execute(cs, """
                CREATE TABLE t_plain (id TEXT PRIMARY KEY, name TEXT NOT NULL);
                CREATE TABLE t_ambig (id TEXT PRIMARY KEY, display_name TEXT NOT NULL, "display name" TEXT NOT NULL);
                CREATE TABLE t_dup (id TEXT PRIMARY KEY, shared TEXT NOT NULL);
                CREATE TABLE t_incompat (id TEXT PRIMARY KEY, count_val TEXT NOT NULL);
                CREATE TABLE t_naive_dto (id TEXT PRIMARY KEY, seen_at);
                """);

            EntityTypeCatalog.Register(typeof(PolyVariant));

            await using var host = await KoanIntegrationHost.Configure()
                .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["Koan:Environment"] = "Test",
                    ["Koan:Data:Sources:RefusalSrc:Adapter"] = "sqlite",
                    ["Koan:Data:Sources:RefusalSrc:ConnectionString"] = cs,
                    ["Koan:Data:Sources:RefusalSrc:StorageLifecycle"] = StorageLifecycle.External.ToString(),
                    ["Koan:Data:Sources:RefusalSrc:Access"] = DataSourceAccess.ReadWrite.ToString()
                })
                .ConfigureServices(services =>
                {
                    services.AddKoan();
                    using var _ = KoanCompositionScope.Enter(services);
                    ManagedFieldRegistry.Register(new ManagedFieldDescriptor(
                        StorageName: "__tenant",
                        ClrType: typeof(string),
                        ValueProvider: () => "t1",
                        AppliesTo: t => t == typeof(ManagedColumnsEntity),
                        RequiredCapability: DataCaps.Isolation.RowScoped));
                })
                .StartAsync(TestContext.Current.CancellationToken);
            using var scope = host.Enter();

            // B2: managed-fields-unsupported
            var b2 = (await FluentActions.Invoking(() => ManagedColumnsEntity.All())
                .Should().ThrowAsync<SchemaMismatchException>()).Which;
            AssertFinding(b2, SchemaInvestigationCodes.ManagedFieldsUnsupported, nameof(ManagedColumnsEntity), "__tenant", "Document");

            // B3: polymorphism-unsupported
            var b3 = (await FluentActions.Invoking(() => PolyRoot.All())
                .Should().ThrowAsync<SchemaMismatchException>()).Which;
            AssertFinding(b3, SchemaInvestigationCodes.PolymorphismUnsupported, nameof(PolyRoot), nameof(PolyRoot), "Document");

            // B4: ttl-unsupported
            var b4 = (await FluentActions.Invoking(() => TtlColumnsEntity.All())
                .Should().ThrowAsync<SchemaMismatchException>()).Which;
            AssertFinding(b4, SchemaInvestigationCodes.TtlUnsupported, nameof(TtlColumnsEntity), nameof(TtlColumnsEntity), "Document");

            // B5: lexical-unsupported
            var b5 = (await FluentActions.Invoking(() => LexicalColumnsEntity.All())
                .Should().ThrowAsync<SchemaMismatchException>()).Which;
            AssertFinding(b5, SchemaInvestigationCodes.LexicalUnsupported, nameof(LexicalColumnsEntity), "[Searchable]", "Document");

            // B6: required-index-unsupported
            var b6 = (await FluentActions.Invoking(() => RequiredIndexColumnsEntity.All())
                .Should().ThrowAsync<SchemaMismatchException>()).Which;
            AssertFinding(b6, SchemaInvestigationCodes.RequiredIndexUnsupported, nameof(RequiredIndexColumnsEntity), "ix_req", "Required");

            // B13: declared-column-absent
            var b13 = (await FluentActions.Invoking(() => DeclaredAbsentEntity.All())
                .Should().ThrowAsync<SchemaMismatchException>()).Which;
            AssertFinding(b13, SchemaInvestigationCodes.DeclaredColumnAbsent, nameof(DeclaredAbsentEntity), "ghost_col", "[NotMapped]");

            // B14: unresolved-property
            var b14 = (await FluentActions.Invoking(() => UnresolvedPropEntity.All())
                .Should().ThrowAsync<SchemaMismatchException>()).Which;
            AssertFinding(b14, SchemaInvestigationCodes.UnresolvedProperty, nameof(UnresolvedPropEntity), "MissingProp", "[Column(");

            // B15: ambiguous-column
            var b15 = (await FluentActions.Invoking(() => AmbiguousEntity.All())
                .Should().ThrowAsync<SchemaMismatchException>()).Which;
            AssertFinding(b15, SchemaInvestigationCodes.AmbiguousColumn, nameof(AmbiguousEntity), "DisplayName", "[Column(");

            // B16: duplicate-column
            var b16 = (await FluentActions.Invoking(() => DuplicateColumnEntity.All())
                .Should().ThrowAsync<SchemaMismatchException>()).Which;
            AssertFinding(b16, SchemaInvestigationCodes.DuplicateColumn, nameof(DuplicateColumnEntity), "shared", "[NotMapped]");

            // B17: type-incompatible
            var b17 = (await FluentActions.Invoking(() => IncompatibleTypeEntity.All())
                .Should().ThrowAsync<SchemaMismatchException>()).Which;
            AssertFinding(b17, SchemaInvestigationCodes.TypeIncompatible, nameof(IncompatibleTypeEntity), "CountVal", "explicit map");

            // B24: naive-timestamp-zone-required (DateTimeOffset on Unknown/untyped column)
            var b24 = (await FluentActions.Invoking(() => NaiveDtoEntity.All())
                .Should().ThrowAsync<SchemaMismatchException>()).Which;
            AssertFinding(b24, SchemaInvestigationCodes.NaiveTimestampZoneRequired, nameof(NaiveDtoEntity), "SeenAt", "DateTime");

            // F4: ambient partition refused on Columns
            using (EntityContext.Partition("p1"))
            {
                await FluentActions.Invoking(() => ValidColumnsEntity.All())
                    .Should().ThrowAsync<NotSupportedException>()
                    .WithMessage($"{SchemaInvestigationCodes.PartitionUnsupported}:*{nameof(ValidColumnsEntity)}*t_plain*");
            }

            // F5: TryCompose refused on Columns
            var composer = (IAnalyticsQueryComposer<ValidColumnsEntity>)host.Services
                .GetRequiredService<IDataService>()
                .GetRepository<ValidColumnsEntity, string>();
            var ok = composer.TryCompose(new StubQuestion(), null, out _, out var corrective);
            ok.Should().BeFalse();
            corrective.Should().StartWith(SchemaInvestigationCodes.AnalyticsUnsupported)
                .And.Contain(nameof(ValidColumnsEntity))
                .And.Contain("Document");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    private static void AssertFinding(
        SchemaMismatchException exception,
        string code,
        string entityName,
        string subjectFragment,
        string correctionKeyword)
    {
        var finding = exception.Findings.Should().Contain(f => f.Code == code).Which;
        finding.Detail.Should().Contain(entityName).And.Contain(subjectFragment).And.Contain(correctionKeyword);
    }

    private static async Task Execute(string connectionString, string sql)
    {
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    private sealed class StubQuestion() : AnalyticsQuestion(
        "q1",
        typeof(ValidColumnsEntity),
        100,
        null,
        [],
        null,
        AnalyticsMeasureKind.Count,
        null,
        null,
        [])
    {
        public override Task<AnalyticsResult> ExecuteAsync(IServiceProvider services, int rowCap, IReadOnlyDictionary<string, object?>? parameterValues, AnalyticsAskOptions? ask, CancellationToken cancellationToken)
            => throw new NotSupportedException();
        public override Task<AnalyticsExplanation> ExplainAsync(IServiceProvider services, IReadOnlyDictionary<string, object?>? parameterValues, CancellationToken cancellationToken)
            => throw new NotSupportedException();
        public override Task<ProjectionRefreshReceipt> RefreshAsync(IServiceProvider services, CancellationToken cancellationToken, string trigger = "programmatic")
            => throw new NotSupportedException();
    }

    [DataSource("Existing")]
    [Storage(Name = "absent_table", Layout = StorageLayout.Columns)]
    private sealed class MissingTableEntity : Entity { public string Name { get; set; } = ""; }

    [DataSource("MissingFile")]
    [Storage(Name = "absent_table", Layout = StorageLayout.Columns)]
    private sealed class MissingFileEntity : Entity { public string Name { get; set; } = ""; }

    [DataSource("RefusalSrc")]
    [Storage(Name = "t_plain", Layout = StorageLayout.Columns)]
    private sealed class ValidColumnsEntity : Entity { public string Name { get; set; } = ""; }

    [DataSource("RefusalSrc")]
    [Storage(Name = "t_plain", Layout = StorageLayout.Columns)]
    private sealed class ManagedColumnsEntity : Entity { public string Name { get; set; } = ""; }

    [DataSource("RefusalSrc")]
    [Storage(Name = "t_plain", Layout = StorageLayout.Columns)]
    private class PolyRoot : Entity { public string Name { get; set; } = ""; }

    private sealed class PolyVariant : PolyRoot { public string Extra { get; set; } = ""; }

    [DataSource("RefusalSrc")]
    [Storage(Name = "t_plain", Layout = StorageLayout.Columns)]
    [ExpiresAfter("1h")]
    private sealed class TtlColumnsEntity : Entity { public string Name { get; set; } = ""; }

    [DataSource("RefusalSrc")]
    [Storage(Name = "t_plain", Layout = StorageLayout.Columns)]
    private sealed class LexicalColumnsEntity : Entity { [Searchable] public string Name { get; set; } = ""; }

    [DataSource("RefusalSrc")]
    [Storage(Name = "t_plain", Layout = StorageLayout.Columns)]
    private sealed class RequiredIndexColumnsEntity : Entity
    {
        [Index(Name = "ix_req", Required = true)]
        public string Name { get; set; } = "";
    }

    [DataSource("RefusalSrc")]
    [Storage(Name = "t_plain", Layout = StorageLayout.Columns)]
    private sealed class DeclaredAbsentEntity : Entity
    {
        [Column("ghost_col")]
        public string Name { get; set; } = "";
    }

    [DataSource("RefusalSrc")]
    [Storage(Name = "t_plain", Layout = StorageLayout.Columns)]
    private sealed class UnresolvedPropEntity : Entity
    {
        public string Name { get; set; } = "";
        public string MissingProp { get; set; } = "";
    }

    [DataSource("RefusalSrc")]
    [Storage(Name = "t_ambig", Layout = StorageLayout.Columns)]
    private sealed class AmbiguousEntity : Entity { public string DisplayName { get; set; } = ""; }

    [DataSource("RefusalSrc")]
    [Storage(Name = "t_dup", Layout = StorageLayout.Columns)]
    private sealed class DuplicateColumnEntity : Entity
    {
        [Column("shared")] public string First { get; set; } = "";
        [Column("shared")] public string Second { get; set; } = "";
    }

    [DataSource("RefusalSrc")]
    [Storage(Name = "t_incompat", Layout = StorageLayout.Columns)]
    private sealed class IncompatibleTypeEntity : Entity { public int CountVal { get; set; } }

    [DataSource("RefusalSrc")]
    [Storage(Name = "t_naive_dto", Layout = StorageLayout.Columns)]
    private sealed class NaiveDtoEntity : Entity { public DateTimeOffset SeenAt { get; set; } }
}
