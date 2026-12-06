using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Core;
using Koan.Data.Core.Options;
using Koan.Data.Relational.Orchestration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.Relational.Tests.Columns;

/// <summary>
/// The three table-ownership laws of the orchestrator (DATA-0183, 03b H): a Foreign table is read from the catalog,
/// never compared and never altered; a Framework table without Koan's document column is refused instead of having
/// the column added (F11); and a projection is never rebuilt over a column that holds its own values, on any ownership.
/// The probe store records every catalog read, every comparison and every mutation, so each fact asserts the decision.
/// </summary>
public sealed class RelationalForeignOwnershipSpec
{
    [Fact]
    public async Task A_foreign_table_is_read_from_the_catalog_and_never_compared()
    {
        using var provider = Host(source => source.Map<FlatOrder>(map => map
            .Container("orders").Key(order => order.Id).Name("ID").Property(order => order.Reference).Name("REF")));
        var ddl = new ProbeDdl(new RelationalTableShape(
            new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase)
            {
                // Types a comparison would reject: the foreign writer's, not Koan's.
                ["ID"] = new("ID", Nullable: false, NativeType: "INTEGER") { Family = RelationalColumnFamily.Integer },
                ["REF"] = new("REF", Nullable: true, NativeType: "INTEGER") { Family = RelationalColumnFamily.Integer }
            },
            ["ID"]));

        var features = new Features("sqlite");
        var validation = await new RelationalSchemaOrchestrator(Hosts.Production()).Validate(
            Mapping<FlatOrder>(provider), ddl, features, Foreign());

        ddl.Describes.Should().Be(1, "all table ownerships share one Describe call");
        features.FamilyLookups.Should().Be(0, "a table Koan does not own is never compared column by column");
        validation.IsServiceable.Should().BeTrue();
    }

    [Fact]
    public async Task A_column_missing_from_a_foreign_table_is_refused_and_never_added()
    {
        using var provider = Host(source => source.Map<FlatOrder>(map => map
            .Container("orders").Key(order => order.Id).Name("ID").Property(order => order.Reference).Name("REF")));
        var ddl = new ProbeDdl(new RelationalTableShape(
            new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase)
            {
                ["ID"] = new("ID", Nullable: false)
            },
            ["ID"]));
        var orchestrator = new RelationalSchemaOrchestrator(Hosts.Production());

        var validation = await orchestrator.Validate(Mapping<FlatOrder>(provider), ddl, new Features("sqlite"), Foreign());
        validation.Findings.Should().ContainSingle(finding => finding.Code == SchemaInvestigationCodes.ColumnMissing)
            .Which.Corrective.Should().BeTrue();

        var ensure = () => orchestrator.EnsureCreated(Mapping<FlatOrder>(provider), ddl, new Features("sqlite"), Foreign());
        (await ensure.Should().ThrowAsync<InvalidOperationException>())
            .Which.Message.Should().Contain("never creates or alters it");
        ddl.Mutations.Should().Be(0);
    }

    [Fact]
    public async Task Indexes_on_a_foreign_table_are_never_built_and_a_required_one_is_refused()
    {
        using var provider = Host(source =>
        {
            source.Map<IndexedOrder>(map => map.Container("indexed")
                .Key(order => order.Id).Name("ID").Property(order => order.Reference).Name("REF"));
            source.Map<RequiredOrder>(map => map.Container("required")
                .Key(order => order.Id).Name("ID").Property(order => order.Reference).Name("REF"));
        });
        var ddl = new ProbeDdl(new RelationalTableShape(
            new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase)
            {
                ["ID"] = new("ID", Nullable: false),
                ["REF"] = new("REF", Nullable: true)
            },
            ["ID"]));
        var orchestrator = new RelationalSchemaOrchestrator(Hosts.Production());
        var features = new Features("sqlite");

        var optional = await orchestrator.EnsureCreated(Mapping<IndexedOrder>(provider), ddl, features, Foreign());
        var required = await orchestrator.Validate(Mapping<RequiredOrder>(provider), ddl, features, Foreign());

        optional.Findings.Should().ContainSingle(finding => finding.Subject == "IndexNotBuilt:ix_ref")
            .Which.Kind.Should().Be(RelationalSchemaFindingKind.Unverified);
        optional.IsServiceable.Should().BeTrue();
        ddl.Mutations.Should().Be(0, "even a store that can index never indexes a table Koan does not own");
        required.Corrective.Should().ContainSingle(finding => finding.Subject == "RequiredIndex")
            .Which.Detail.Should().Contain("does not build indexes on a table it does not own");
    }

    [Fact]
    public async Task F11_a_convention_table_without_the_document_column_is_refused_before_any_column_is_added()
    {
        using var provider = Host(_ => { });
        var ddl = new ProbeDdl(new RelationalTableShape(
            new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase)
            {
                ["Id"] = new("Id", Nullable: false),
                ["name"] = new("name", Nullable: true)
            },
            ["Id"]));

        var ensure = () => new RelationalSchemaOrchestrator(Hosts.Production()).EnsureCreated(
            Document<Reading>(provider), ddl, new Features("sqlite"), Framework());

        var thrown = (await ensure.Should().ThrowAsync<SchemaMismatchException>()).Which;
        thrown.Findings.Should().ContainSingle(finding => finding.Code == SchemaInvestigationCodes.ForeignTable)
            .Which.Detail.Should().Contain("Layout = StorageLayout.Columns").And.Contain(".Object(");
        ddl.Mutations.Should().Be(0, "adding the column would make every existing row load as an empty entity");
    }

    [Fact]
    public async Task An_explicit_map_still_adds_its_missing_column()
    {
        using var provider = Host(source => source.Map<FlatOrder>(map => map
            .Container("orders").Key(order => order.Id).Name("ID").Property(order => order.Reference).Name("REF")));
        var ddl = new ProbeDdl(new RelationalTableShape(
            new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase) { ["ID"] = null },
            ["ID"]));

        await new RelationalSchemaOrchestrator(Hosts.Development()).EnsureCreated(
            Mapping<FlatOrder>(provider), ddl, new Features("sqlite"),
            new RelationalSchemaPolicy { DefaultSchema = "main", Ddl = RelationalDdlPolicy.AutoCreate });

        ddl.AddedColumns.Should().Equal("REF");
    }

    [Fact]
    public async Task A_projection_is_never_rebuilt_over_a_column_that_holds_its_own_values()
    {
        using var provider = Host(_ => { });
        var ddl = new ProbeDdl(new RelationalTableShape(
            new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase)
            {
                ["Id"] = new("Id", Nullable: false, NativeType: "TEXT") { Family = RelationalColumnFamily.Text },
                ["Json"] = new("Json", Nullable: true, NativeType: "JSON") { Family = RelationalColumnFamily.Json },
                ["Rank"] = new("Rank", Nullable: true, IsProjected: false, NativeType: "INTEGER") { Family = RelationalColumnFamily.Integer }
            },
            ["Id"]));

        var ensure = () => new RelationalSchemaOrchestrator(Hosts.Production()).EnsureCreated(
            Document<Reading>(provider), ddl, new Features("mysql", projects: true), Framework());

        var thrown = (await ensure.Should().ThrowAsync<SchemaMismatchException>()).Which;
        thrown.Findings.Should().ContainSingle(finding => finding.Code == SchemaInvestigationCodes.ProjectionOverValue)
            .Which.Subject.Should().Be("Rank");
        ddl.Rebuilds.Should().BeEmpty();
    }

    [Fact]
    public async Task Framework_and_unspecified_ownership_never_read_the_report_grade_catalog()
    {
        using var provider = Host(source => source.Map<FlatOrder>(map => map
            .Container("orders").Key(order => order.Id).Name("ID").Property(order => order.Reference).Name("REF")));
        var orchestrator = new RelationalSchemaOrchestrator(Hosts.Production());
        var document = new ProbeDdl(new RelationalTableShape(
            new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase)
            {
                ["Id"] = new("Id", Nullable: false, NativeType: "TEXT") { Family = RelationalColumnFamily.Text },
                ["Json"] = new("Json", Nullable: true, NativeType: "JSON") { Family = RelationalColumnFamily.Json }
            },
            ["Id"]));
        var flat = new ProbeDdl(new RelationalTableShape(
            new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase)
            {
                ["ID"] = new("ID", Nullable: false, NativeType: "TEXT") { Family = RelationalColumnFamily.Text },
                ["REF"] = new("REF", Nullable: true, NativeType: "TEXT") { Family = RelationalColumnFamily.Text }
            },
            ["ID"]));

        await orchestrator.Validate(Document<Reading>(provider), document, new Features("sqlite"), Framework());
        await orchestrator.Validate(Mapping<FlatOrder>(provider), flat, new Features("sqlite"),
            new RelationalSchemaPolicy { DefaultSchema = "main" });

        document.Describes.Should().Be(1);
        flat.Describes.Should().Be(1);
    }

    private static RelationalSchemaPolicy Foreign() => new()
    {
        DefaultSchema = "main",
        Ddl = RelationalDdlPolicy.AutoCreate,
        TableOwnership = RelationalTableOwnership.Foreign
    };

    private static RelationalSchemaPolicy Framework() => new()
    {
        DefaultSchema = "main",
        Ddl = RelationalDdlPolicy.AutoCreate,
        TableOwnership = RelationalTableOwnership.Framework
    };

    private static MappingPlan Document<TEntity>(IServiceProvider provider) =>
        provider.GetRequiredService<IDataMappingPlans>().GetOrAdd<TEntity>(
            "Legacy", new MappingConvention(StorageAddress.From("main", "READING"), "Id", "Json"));

    private static MappingPlan Mapping<TEntity>(IServiceProvider provider)
        where TEntity : class =>
        provider.GetRequiredService<IDataMappingPlans>().Require<TEntity>("Legacy");

    private static ServiceProvider Host(Action<DataSourceBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddKoan(koan => configure(koan.Data.Source("Legacy")));
        return services.BuildServiceProvider();
    }

    public sealed class FlatOrder : IEntity<string>
    {
        public string Id { get; set; } = "o";
        public string Reference { get; set; } = "";
    }

    public sealed class IndexedOrder : IEntity<string>
    {
        public string Id { get; set; } = "i";

        [Index(Name = "ix_ref")]
        public string Reference { get; set; } = "";
    }

    public sealed class RequiredOrder : IEntity<string>
    {
        public string Id { get; set; } = "r";

        [Index(Name = "ix_required_ref", Required = true)]
        public string Reference { get; set; } = "";
    }

    public sealed class Reading : IEntity<string>
    {
        public string Id { get; set; } = "r";
        public int Rank { get; set; }
    }

    private sealed class Features(string provider, bool projects = false)
        : TestJsonRelationalDialect(provider, maxDepth: projects ? int.MaxValue : 0, projectsScalarColumns: projects)
    {
        public int FamilyLookups { get; private set; }

        public override RelationalColumnFamily FamilyOf(string nativeType)
        {
            FamilyLookups++;
            return base.FamilyOf(nativeType);
        }
    }

    /// <summary>A store that answers one shape and counts every describe call and mutation.</summary>
    private sealed class ProbeDdl(RelationalTableShape? shape) : IRelationalDdlSession
    {
        private readonly List<string> _rebuilds = [];
        private readonly List<string> _added = [];

        public int Describes { get; private set; }
        public int Mutations { get; private set; }
        public IReadOnlyList<string> Rebuilds => _rebuilds;
        public IReadOnlyList<string> AddedColumns => _added;

        public Task<RelationalTableShape?> Describe(RelationalTableDefinition table, CancellationToken ct = default)
        {
            Describes++;
            return Task.FromResult(shape);
        }

        public Task Create(RelationalTableDefinition table, CancellationToken ct = default) => Mutated();

        public Task AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column, CancellationToken ct = default)
        {
            _added.Add(column.Name);
            return Mutated();
        }

        public Task CreateIndex(RelationalTableDefinition table, RelationalIndexDefinition index, bool replace = false, CancellationToken ct = default) =>
            Mutated();

        public Task RebuildProjection(RelationalTableDefinition table, RelationalColumnDefinition column, CancellationToken ct = default)
        {
            _rebuilds.Add(column.Name);
            return Mutated();
        }

        private Task Mutated()
        {
            Mutations++;
            return Task.CompletedTask;
        }
    }
}
