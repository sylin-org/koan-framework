using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Connector.Cockroach;
using Koan.Data.Core;
using Koan.Data.Core.Options;
using Koan.Data.Relational.Initialization;
using Koan.Data.Relational.Orchestration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.Relational.Tests;

public sealed class RelationalOwnershipSpec
{
    [Fact]
    public async Task Schema_and_resolved_table_remain_request_local()
    {
        using var provider = Host(source =>
        {
            source.Map<OrderA>(map => map.Container("orders_a").Key(order => order.Id).Name("ID"));
            source.Map<OrderB>(map => map.Container("orders_b").Key(order => order.Id).Name("ID"));
        });
        var orchestrator = new RelationalSchemaOrchestrator(Hosts.Production());
        var ddl = new ProbeDdl();

        var strict = await orchestrator.Validate(
            Mapping<OrderA>(provider),
            ddl,
            new Features("postgres"),
            new RelationalSchemaPolicy
            {
                DefaultSchema = "tenant_a",
                Matching = RelationalSchemaMatchingMode.Strict,
                Ddl = RelationalDdlPolicy.NoDdl
            });

        var relaxed = await orchestrator.Validate(
            Mapping<OrderB>(provider),
            ddl,
            new Features("sqlite"),
            new RelationalSchemaPolicy
            {
                DefaultSchema = "main",
                Matching = RelationalSchemaMatchingMode.Relaxed,
                Ddl = RelationalDdlPolicy.AutoCreate
            });

        strict.Plan.Table.Schema.Should().Be("tenant_a");
        strict.Plan.Table.Name.Should().Be("orders_a");
        relaxed.Plan.Table.Schema.Should().Be("main");
        relaxed.Plan.Table.Name.Should().Be("orders_b");

        // An absent table is not serviceable on any matching mode. Relaxed tolerates drift, not absence.
        strict.State.Should().Be("Unhealthy");
        relaxed.State.Should().Be("Unhealthy");
    }

    [Fact]
    public async Task Matching_mode_decides_whether_drift_stops_the_mapping()
    {
        using var provider = Host(source => source.Map<OrderA>(map => map
            .Container("orders_a")
            .Key(order => order.Id).Name("ID")
            .Property(order => order.Reference).Name("REF")));
        var orchestrator = new RelationalSchemaOrchestrator(Hosts.Production());
        var mapping = Mapping<OrderA>(provider);
        // The key is as declared; an ordinary scalar is not. Nothing about that stops a read or a write.
        var ddl = new ProbeDdl(new RelationalTableShape(
            new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase)
            {
                ["ID"] = new("ID", Nullable: false, NativeType: "TEXT") { Family = RelationalColumnFamily.Text },
                ["REF"] = new("REF", Nullable: true, NativeType: "INTEGER") { Family = RelationalColumnFamily.Integer }
            },
            ["ID"]));

        var relaxed = await orchestrator.Validate(
            mapping, ddl, new Features("sqlite"), new RelationalSchemaPolicy { DefaultSchema = "main" });
        var strict = await orchestrator.Validate(
            mapping, ddl, new Features("sqlite"),
            new RelationalSchemaPolicy { DefaultSchema = "main", Matching = RelationalSchemaMatchingMode.Strict });

        relaxed.Findings.Should().ContainSingle(finding => finding.Subject == "REF");
        relaxed.IsComplete.Should().BeFalse("the difference is reported either way");
        relaxed.IsServiceable.Should().BeTrue("Relaxed matching tolerates drift outside identity");
        relaxed.State.Should().Be("Degraded");

        strict.IsServiceable.Should().BeFalse();
        strict.Corrective.Should().ContainSingle(finding => finding.Subject == "REF");
        strict.State.Should().Be("Unhealthy");
    }

    [Fact]
    public async Task Identity_drift_stops_the_mapping_on_every_matching_mode()
    {
        using var provider = Host(source => source.Map<OrderA>(map => map
            .Container("orders_a")
            .Key(order => order.Id).Name("ID")));
        var orchestrator = new RelationalSchemaOrchestrator(Hosts.Production());
        // The store addresses rows by a different column than the mapping does, so no read or write is safe.
        var ddl = new ProbeDdl(new RelationalTableShape(
            new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase)
            {
                ["ID"] = new("ID", Nullable: false, NativeType: "TEXT") { Family = RelationalColumnFamily.Text },
                ["LEGACY_KEY"] = new("LEGACY_KEY", Nullable: false, NativeType: "TEXT") { Family = RelationalColumnFamily.Text }
            },
            ["LEGACY_KEY"]));

        var validation = await orchestrator.Validate(
            Mapping<OrderA>(provider), ddl, new Features("sqlite"),
            new RelationalSchemaPolicy { DefaultSchema = "main" });

        validation.IsServiceable.Should().BeFalse();
        validation.Corrective.Should().ContainSingle(finding => finding.Subject == "PrimaryKey");
    }

    [Fact]
    public async Task A_required_index_this_store_cannot_build_refuses_the_container()
    {
        using var provider = Host(source =>
        {
            source.Map<HotPath>(map => map.Container("hot")
                .Key(order => order.Id).Name("ID")
                .Property(order => order.Lookup).Name("Lookup"));
            source.Map<ColdPath>(map => map.Container("cold")
                .Key(order => order.Id).Name("ID")
                .Property(order => order.Lookup).Name("Lookup"));
        });
        var orchestrator = new RelationalSchemaOrchestrator(Hosts.Production());
        var features = new Features("sqlite", canIndexKey: false);
        var policy = new RelationalSchemaPolicy { DefaultSchema = "main" };
        // This store answers CanIndexKey = false, so neither index can be built.
        var ddl = new ProbeDdl(new RelationalTableShape(
            new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase)
            {
                ["ID"] = null,
                ["Lookup"] = null
            },
            ["ID"]));

        var required = await orchestrator.Validate(Mapping<HotPath>(provider), ddl, features, policy);
        var optional = await orchestrator.Validate(Mapping<ColdPath>(provider), ddl, features, policy);

        // The shortfall is identical. What differs is that one application said it cannot work around it.
        optional.IsServiceable.Should().BeTrue("an index that cannot be built still leaves the reads correct");
        optional.State.Should().Be("Degraded");

        required.IsServiceable.Should().BeFalse();
        required.Corrective.Should().ContainSingle(finding => finding.Subject == "RequiredIndex")
            .Which.Detail.Should().Contain("ix_hot_lookup").And.Contain("sqlite");
    }

    [Fact]
    public void Functional_relational_module_is_the_single_orchestrator_owner()
    {
        var services = new ServiceCollection();
        var module = new RelationalModule();

        module.Register(services);
        module.Register(services);

        services.Count(x => x.ServiceType == typeof(IRelationalSchemaOrchestrator)).Should().Be(1);
    }

    [Fact]
    public void Cockroach_does_not_reference_or_activate_the_postgres_connector()
    {
        var references = typeof(CockroachProvider).Assembly
            .GetReferencedAssemblies()
            .Select(x => x.Name);

        references.Should().NotContain("Koan.Data.Connector.Postgres");
        references.Should().Contain("Koan.Data.Relational.Npgsql");
    }

    [Fact]
    public async Task Disabled_ddl_cannot_add_columns_to_an_existing_table()
    {
        using var provider = Host(source => source.Map<OrderA>(map => map
            .Container("orders_a")
            .Key(order => order.Id).Name("ID")
            .Property(order => order.Reference).Name("REF")));
        var orchestrator = new RelationalSchemaOrchestrator(Hosts.Production());
        var ddl = new ProbeDdl(new RelationalTableShape(
            new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase) { ["ID"] = null },
            ["ID"]));

        var action = () => orchestrator.EnsureCreated(
            Mapping<OrderA>(provider),
            ddl,
            new Features("sqlite"),
            new RelationalSchemaPolicy { DefaultSchema = "main", Ddl = RelationalDdlPolicy.NoDdl });

        await action.Should().ThrowAsync<InvalidOperationException>();
        ddl.Mutations.Should().Be(0);
    }

    [Fact]
    public async Task A_stale_projection_is_rebuilt_under_the_consent_that_would_have_created_it()
    {
        using var provider = Host(_ => { });
        var orchestrator = new RelationalSchemaOrchestrator(Hosts.Development());
        // The store holds the column with a stale projection recipe stamp — nothing about its type says so.
        var features = new Features("mysql", projects: true);
        var ddl = new ProbeDdl(DocumentShape(rankStamp: "stale-recipe"), features);

        var validation = await orchestrator.EnsureCreated(
            Document<Reading>(provider),
            ddl,
            features,
            new RelationalSchemaPolicy { DefaultSchema = "main", Ddl = RelationalDdlPolicy.AutoCreate });

        ddl.Rebuilds.Should().Equal("Rank");
        validation.State.Should().Be("Healthy", "the boot that noticed the drift is the boot that repaired it");
    }

    [Fact]
    public async Task A_stale_projection_is_reported_rather_than_rebuilt_without_ddl_consent()
    {
        using var provider = Host(_ => { });
        var orchestrator = new RelationalSchemaOrchestrator(Hosts.Production());
        var features = new Features("mysql", projects: true);
        var ddl = new ProbeDdl(DocumentShape(rankStamp: "stale-recipe"), features);

        var validation = await orchestrator.EnsureCreated(
            Document<Reading>(provider),
            ddl,
            features,
            new RelationalSchemaPolicy { DefaultSchema = "main", Ddl = RelationalDdlPolicy.NoDdl });

        // Repair is a mutation, so it needs the consent every other mutation needs. Without it the difference is
        // still named, and reads still resolve through the document.
        ddl.Rebuilds.Should().BeEmpty();
        ddl.Mutations.Should().Be(0);
        validation.State.Should().Be("Degraded");
        validation.Findings.Should().Contain(finding => finding.Subject == "Rank");
    }

    [Fact]
    public async Task Drift_on_a_column_that_holds_its_own_value_is_refused_rather_than_rebuilt()
    {
        using var provider = Host(_ => { });
        var orchestrator = new RelationalSchemaOrchestrator(Hosts.Production());
        // The structured root is where the entity lives. Rebuilding it would not recompute anything; it would
        // destroy the rows. Repair stops at columns the store derives.
        var features = new Features("mysql", projects: true);
        var ddl = new ProbeDdl(DocumentShape(jsonFamily: RelationalColumnFamily.Text), features);

        var action = () => orchestrator.EnsureCreated(
            Document<Reading>(provider),
            ddl,
            features,
            new RelationalSchemaPolicy { DefaultSchema = "main", Ddl = RelationalDdlPolicy.AutoCreate });

        await action.Should().ThrowAsync<SchemaMismatchException>();
        ddl.Rebuilds.Should().BeEmpty();
    }

    [Fact]
    public async Task Key_column_nullable_and_key_collation_requirement_fail_closed_through_family_of()
    {
        using var provider = Host(source => source.Map<OrderA>(map => map
            .Container("orders_a")
            .Key(order => order.Id).Name("ID")
            .Property(order => order.Reference).Name("REF")));
        var orchestrator = new RelationalSchemaOrchestrator(Hosts.Production());
        var policy = new RelationalSchemaPolicy { DefaultSchema = "main" };

        // 1. Nullable primary key fails closed even when family matches.
        var nullableKeyDdl = new ProbeDdl(new RelationalTableShape(
            new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase)
            {
                ["ID"] = new("ID", Nullable: true, NativeType: "TEXT") { Family = RelationalColumnFamily.Text },
                ["REF"] = new("REF", Nullable: false, NativeType: "TEXT") { Family = RelationalColumnFamily.Text }
            },
            ["ID"]));
        var nullableKey = await orchestrator.Validate(Mapping<OrderA>(provider), nullableKeyDdl, new Features("sqlite"), policy);
        nullableKey.IsServiceable.Should().BeFalse("identity columns must reject nulls");
        nullableKey.Corrective.Should().ContainSingle(finding => finding.Subject == "ID");

        // 2. Store key collation requirement (such as MySQL utf8mb4_bin) is read from StoreType + FamilyOf alone.
        var binaryKeyDialect = new BinaryCollationDialect();
        var wrongCollationDdl = new ProbeDdl(new RelationalTableShape(
            new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase)
            {
                ["ID"] = new("ID", Nullable: false, NativeType: "varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci")
                {
                    Family = RelationalColumnFamily.Text
                },
                ["REF"] = new("REF", Nullable: true, NativeType: "longtext CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci")
                {
                    Family = RelationalColumnFamily.Text
                }
            },
            ["ID"]));
        var collation = await orchestrator.Validate(Mapping<OrderA>(provider), wrongCollationDdl, binaryKeyDialect, policy);
        collation.IsServiceable.Should().BeFalse("wrong key collation violates the store's key comparison requirement");
        collation.Corrective.Should().ContainSingle(finding => finding.Subject == "ID");
    }

    [Fact]
    public async Task Index_drift_degrades_when_gate_closed_fails_when_required_and_repairs_when_open()
    {
        using var provider = Host(source =>
        {
            source.Map<ColdPath>(map => map.Container("cold")
                .Key(order => order.Id).Name("ID")
                .Property(order => order.Lookup).Name("Lookup"));
            source.Map<HotPath>(map => map.Container("hot")
                .Key(order => order.Id).Name("ID")
                .Property(order => order.Lookup).Name("Lookup"));
        });
        var dialect = new Features("sqlite");
        var closedOrchestrator = new RelationalSchemaOrchestrator(Hosts.Production());
        var openOrchestrator = new RelationalSchemaOrchestrator(Hosts.Development());
        var policy = new RelationalSchemaPolicy { DefaultSchema = "main" };

        var coldShape = new RelationalTableShape(
            new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase)
            {
                ["ID"] = new("ID", Nullable: false, NativeType: "TEXT") { Family = RelationalColumnFamily.Text },
                ["Lookup"] = new("Lookup", Nullable: true, NativeType: "TEXT") { Family = RelationalColumnFamily.Text }
            },
            ["ID"],
            [],
            [new RelationalIndexState("ix_cold_lookup", "DROP INDEX \"ix_cold_lookup\";")]);
        var coldDdl = new ProbeDdl(coldShape, dialect);
        coldDdl.SeedStamp("main", "cold", "ix_cold_lookup", "stale-stamp");

        var closedCold = await closedOrchestrator.Validate(Mapping<ColdPath>(provider), coldDdl, dialect, policy);
        closedCold.State.Should().Be("Degraded");
        closedCold.Findings.Should().Contain(f => f.Subject == "Index:ix_cold_lookup");
        closedCold.IsServiceable.Should().BeTrue("non-required index drift never stops reads/writes");

        var repairedCold = await openOrchestrator.EnsureCreated(Mapping<ColdPath>(provider), coldDdl, dialect, policy);
        repairedCold.State.Should().Be("Healthy");
        coldDdl.ReplacedIndexes.Should().Equal("ix_cold_lookup");

        var hotShape = new RelationalTableShape(
            new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase)
            {
                ["ID"] = new("ID", Nullable: false, NativeType: "TEXT") { Family = RelationalColumnFamily.Text },
                ["Lookup"] = new("Lookup", Nullable: true, NativeType: "TEXT") { Family = RelationalColumnFamily.Text }
            },
            ["ID"],
            [],
            [new RelationalIndexState("ix_hot_lookup", "DROP INDEX \"ix_hot_lookup\";")]);
        var hotDdl = new ProbeDdl(hotShape, dialect);
        hotDdl.SeedStamp("main", "hot", "ix_hot_lookup", "stale-stamp");

        var closedHot = () => closedOrchestrator.EnsureCreated(Mapping<HotPath>(provider), hotDdl, dialect, policy);
        await closedHot.Should().ThrowAsync<SchemaMismatchException>();

        var repairedHot = await openOrchestrator.EnsureCreated(Mapping<HotPath>(provider), hotDdl, dialect, policy);
        repairedHot.State.Should().Be("Healthy");
        hotDdl.ReplacedIndexes.Should().Equal("ix_hot_lookup");
    }

    [Fact]
    public void Index_exceeding_max_depth_is_refused_in_compose_plan()
    {
        using var provider = Host(source => source.Map<NestedIndexProbe>(map => map
            .Container("nested_idx")
            .Key(x => x.Id).Name("ID")
            .Property(x => x.City).Path("Json", "Address", "City")));
        var orchestrator = new RelationalSchemaOrchestrator(Hosts.Development());
        var shallow = new Features("firebird", maxDepth: 1);

        var plan = orchestrator.Plan(Mapping<NestedIndexProbe>(provider), shallow, new RelationalSchemaPolicy { DefaultSchema = "main" });
        plan.RefusedRequirements.Should().ContainSingle(static msg => msg.Contains("MaxDepth=1"));
    }

    public sealed class NestedIndexProbe : IEntity<string>
    {
        public string Id { get; set; } = "n";

        [Index(Name = "ix_nested_city", Required = true)]
        public string City { get; set; } = "";
    }

    /// <summary>The document shape every relational store compiles for an Entity: a key, the document, and the
    /// scalar columns the store projects out of it.</summary>
    private static MappingPlan Document<TEntity>(IServiceProvider provider) =>
        provider.GetRequiredService<IDataMappingPlans>().GetOrAdd<TEntity>(
            "Legacy", new MappingConvention(StorageAddress.From("main", "READING"), "Id", "Json"));

    private static RelationalTableShape DocumentShape(
        RelationalColumnFamily jsonFamily = RelationalColumnFamily.Json,
        string? rankStamp = null) => new(
        new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Id"] = new("Id", Nullable: false, NativeType: "TEXT") { Family = RelationalColumnFamily.Text },
            ["Json"] = new("Json", Nullable: true, NativeType: jsonFamily.ToString()) { Family = jsonFamily },
            ["Rank"] = new("Rank", Nullable: true, IsProjected: true, NativeType: "INTEGER", ProjectionStamp: rankStamp)
            {
                Family = RelationalColumnFamily.Integer
            }
        },
        ["Id"]);

    private static MappingPlan Mapping<TEntity>(IServiceProvider provider)
        where TEntity : class =>
        provider.GetRequiredService<IDataMappingPlans>().Require<TEntity>("Legacy");

    private static ServiceProvider Host(Action<DataSourceBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddKoan(koan => configure(koan.Data.Source("Legacy")));
        return services.BuildServiceProvider();
    }

    public sealed class OrderA : IEntity<string>
    {
        public string Id { get; set; } = "a";
        public string Reference { get; set; } = "";
    }

    public sealed class OrderB : IEntity<string>
    {
        public string Id { get; set; } = "b";
    }

    public sealed class HotPath : IEntity<string>
    {
        public string Id { get; set; } = "h";

        [Index(Name = "ix_hot_lookup", Required = true)]
        public string Lookup { get; set; } = "";
    }

    public sealed class ColdPath : IEntity<string>
    {
        public string Id { get; set; } = "c";

        [Index(Name = "ix_cold_lookup")]
        public string Lookup { get; set; } = "";
    }

    public sealed class Reading : IEntity<string>
    {
        public string Id { get; set; } = "r";
        public int Rank { get; set; }
    }

    private sealed class Features(string provider, bool projects = false, bool canIndexKey = true, int? maxDepth = null)
        : TestJsonRelationalDialect(provider, maxDepth: maxDepth ?? (projects ? int.MaxValue : 0), projectsScalarColumns: projects)
    {
        public override bool CanIndexKey(Type physicalType) => canIndexKey;
    }

    private sealed class BinaryCollationDialect() : TestRelationalDialect("mysql")
    {
        public override string StoreType(RelationalColumnDefinition column) =>
            column.IsIdentity ? "varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin" : base.StoreType(column);
    }

    /// <summary>A store that reports one shape and records the grammar it was asked to speak, so the spec can
    /// assert the decision rather than a sample of its effects.</summary>
    private sealed class ProbeDdl(RelationalTableShape? shape = null, IRelationalDialect? dialect = null)
        : IRelationalDdlExecutor
    {
        private readonly Dictionary<string, RelationalColumnState?> _columns = shape is null
            ? new(StringComparer.OrdinalIgnoreCase)
            : new(shape.Columns, StringComparer.OrdinalIgnoreCase);
        private readonly List<RelationalIndexState> _indexes = shape is null
            ? []
            : [.. shape.Indexes];
        private readonly Dictionary<string, string> _stamps = new(StringComparer.Ordinal);
        private bool _stampsEnabled;
        private readonly List<string> _rebuilds = [];
        private readonly List<string> _replacedIndexes = [];

        public int Mutations { get; private set; }

        /// <summary>Columns this store was asked to restate, in order.</summary>
        public IReadOnlyList<string> Rebuilds => _rebuilds;

        public IReadOnlyList<string> ReplacedIndexes => _replacedIndexes;

        public void SeedStamp(string schema, string table, string indexName, string stamp)
        {
            _stampsEnabled = true;
            _stamps[RelationalStampStore.IndexSlot(new RelationalTableDefinition(schema, table, [], ["Id"]), indexName)] = stamp;
        }

        public Task<RelationalTableShape?> Describe(RelationalTableDefinition table, CancellationToken ct = default)
            => Task.FromResult(shape is null ? null : shape with { Columns = _columns, Indexes = _indexes });

        public Task RebuildProjection(
            RelationalTableDefinition table,
            RelationalColumnDefinition column,
            CancellationToken ct = default)
        {
            _rebuilds.Add(column.Name);
            // The column now computes what the mapping asked for, so the re-validation that follows sees it.
            if (_columns.TryGetValue(column.Name, out var state) && state is not null && dialect is not null)
                _columns[column.Name] = state with { ProjectionStamp = RelationalProjectionStamp.For(dialect, column) };
            return Mutated();
        }

        public Task Create(RelationalTableDefinition table, CancellationToken ct = default) => Mutated();

        public Task AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column, CancellationToken ct = default)
            => Mutated();

        public Task CreateIndex(
            RelationalTableDefinition table,
            RelationalIndexDefinition index,
            bool replace = false,
            CancellationToken ct = default)
        {
            if (replace) _replacedIndexes.Add(index.Name);
            if (!_indexes.Any(i => string.Equals(i.Name, index.Name, StringComparison.OrdinalIgnoreCase)))
                _indexes.Add(new RelationalIndexState(index.Name, $"DROP INDEX \"{index.Name}\";"));
            return Mutated();
        }

        public Task<IReadOnlyDictionary<string, string>?> ReadStamps(
            string schema,
            IReadOnlyList<string> slots,
            CancellationToken ct = default)
        {
            if (!_stampsEnabled) return Task.FromResult<IReadOnlyDictionary<string, string>?>(null);
            var subset = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var slot in slots)
                if (_stamps.TryGetValue(slot, out var value))
                    subset[slot] = value;
            return Task.FromResult<IReadOnlyDictionary<string, string>?>(subset);
        }

        public Task WriteStamp(string schema, string slot, string stamp, CancellationToken ct = default)
        {
            _stampsEnabled = true;
            _stamps[slot] = stamp;
            return Task.CompletedTask;
        }

        private Task Mutated()
        {
            Mutations++;
            return Task.CompletedTask;
        }
    }
}
