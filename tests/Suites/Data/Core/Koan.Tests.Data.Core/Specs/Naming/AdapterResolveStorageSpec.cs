using Koan.Data.Core.Naming;
using System;
using System.Threading;
using AwesomeAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Connector.InMemory;
using Koan.Data.Connector.Json;
using Koan.Data.Connector.Sqlite;
using Koan.Data.Core;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Naming;

/// <summary>
/// Per-factory specs for <see cref="INamingProvider.ResolveStorage"/> introduced in DATA-0095
/// Phase 1c.2.a. The matrix exercises the happy path; these tests exercise the contract:
/// - Null / whitespace / empty partition all produce the same un-suffixed name
/// - GUID partitions get adapter-specific normalization (Sqlite "N" format)
/// - Named partitions go through adapter sanitization
/// - Distinct (Type, partition) pairs produce distinct names (issued once per variant: StorageVariantsSpec)
/// </summary>
public class AdapterResolveStorageSpec
{
    public class Widget : Koan.Data.Core.Model.Entity
    {
        public string Name { get; set; } = "";
    }

    [Fact]
    public void InMemory_nullPartition_returnsBaseName()
    {
        INamingProvider factory = new InMemoryAdapterFactory();
        var sp = BuildEmptySp();

        factory.ResolveStorage(typeof(Widget), partition: null, sp).Should().Be("Widget");
    }

    [Fact]
    public void InMemory_whitespacePartition_treatedAsNull()
    {
        INamingProvider factory = new InMemoryAdapterFactory();
        var sp = BuildEmptySp();

        factory.ResolveStorage(typeof(Widget), partition: "   ", sp).Should().Be("Widget");
        factory.ResolveStorage(typeof(Widget), partition: "", sp).Should().Be("Widget");
    }

    [Fact]
    public void InMemory_namedPartition_appendedAfterSeparator()
    {
        INamingProvider factory = new InMemoryAdapterFactory();
        var sp = BuildEmptySp();

        factory.ResolveStorage(typeof(Widget), partition: "alpha", sp).Should().Be("Widget#alpha");
    }

    [Fact]
    public void InMemory_partitionWhitespaceTrimmed()
    {
        INamingProvider factory = new InMemoryAdapterFactory();
        var sp = BuildEmptySp();

        factory.ResolveStorage(typeof(Widget), partition: "  alpha  ", sp).Should().Be("Widget#alpha");
    }

    [Fact]
    public void Json_namedPartition_appendedAfterSeparator()
    {
        INamingProvider factory = new JsonAdapterFactory();
        var sp = BuildSpWithOptions(s => s.Configure<JsonDataOptions>(_ => { }));

        // The JSON adapter names files, and every file Koan emits is lower case (ARCH-0159).
        factory.ResolveStorage(typeof(Widget), partition: "tenant-7", sp).Should().Be("widget#tenant-7");
    }

    // ARCH-0159: a partition is one name however it is cased or padded, on a store that keeps letter case (SQLite,
    // in-memory) as on one that folds it (JSON).
    [Theory]
    [InlineData("Tenant-7")]
    [InlineData("TENANT-7")]
    [InlineData(" tenant-7 ")]
    public void Every_spelling_of_a_partition_issues_the_same_container_name_on_every_store(string spelling)
    {
        INamingProvider sqlite = new SqliteProvider();
        var sqliteSp = BuildSpWithSqlite();
        sqlite.ResolveStorage(typeof(Widget), spelling, sqliteSp)
            .Should().Be(sqlite.ResolveStorage(typeof(Widget), "tenant-7", sqliteSp))
            .And.EndWith("#tenant-7");

        INamingProvider json = new JsonAdapterFactory();
        var jsonSp = BuildSpWithOptions(s => s.Configure<JsonDataOptions>(_ => { }));
        json.ResolveStorage(typeof(Widget), spelling, jsonSp).Should().Be("widget#tenant-7");
    }

    [Theory]
    [InlineData("Acme", "acme")]
    [InlineData(" ACME ", "acme")]
    [InlineData("acme", "acme")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void The_ambient_context_holds_a_partition_in_its_one_spelling(string? given, string? held)
    {
        new EntityContext.ContextState(partition: given).Partition.Should().Be(held);
        (new EntityContext.ContextState() with { Partition = given }).Partition.Should().Be(held);
        Koan.Core.Naming.PartitionName.Normalize(given).Should().Be(held);
    }

    [Fact]
    public void Sqlite_guidPartition_normalizedToNFormat()
    {
        INamingProvider factory = new SqliteProvider();
        var sp = BuildSpWithSqlite();

        var guid = new Guid("019a5aff-79cb-7815-8dae-3700a698f840");
        var name = factory.ResolveStorage(typeof(Widget), guid.ToString("D"), sp);

        // SQLite normalizes GUIDs to lowercase, no hyphens.
        name.Should().EndWith("#019a5aff79cb78158dae3700a698f840");
    }

    [Fact]
    public void Sqlite_namedPartition_sanitizedForTableName()
    {
        INamingProvider factory = new SqliteProvider();
        var sp = BuildSpWithSqlite();

        // SQLite SanitizeForSqlite keeps letters/digits/hyphen/dot/underscore.
        // Pipes, spaces, and slashes get replaced with underscore.
        var name = factory.ResolveStorage(typeof(Widget), "alpha/beta gamma|delta", sp);
        name.Should().EndWith("#alpha_beta_gamma_delta");
    }

    [Fact]
    public void Names_distinguishPartitions()
    {
        INamingProvider factory = new InMemoryAdapterFactory();
        var sp = BuildEmptySp();

        var alpha = factory.ResolveStorage(typeof(Widget), "alpha", sp);
        var beta = factory.ResolveStorage(typeof(Widget), "beta", sp);
        var none = factory.ResolveStorage(typeof(Widget), null, sp);

        alpha.Should().NotBe(beta);
        alpha.Should().NotBe(none);
        beta.Should().NotBe(none);
    }

    [Fact]
    public void Names_distinguishEntityTypes()
    {
        INamingProvider factory = new InMemoryAdapterFactory();
        var sp = BuildEmptySp();

        factory.ResolveStorage(typeof(Widget), "alpha", sp).Should().Be("Widget#alpha");
        factory.ResolveStorage(typeof(OtherEntity), "alpha", sp).Should().Be("OtherEntity#alpha");
    }

    [Fact]
    public void WhitespacePartitions_nameTheUnpartitionedContainer()
    {
        // "  ", "", and null all canonicalize to no partition.
        INamingProvider factory = new InMemoryAdapterFactory();
        var sp = BuildEmptySp();

        var fromNull = factory.ResolveStorage(typeof(Widget), null, sp);
        var fromEmpty = factory.ResolveStorage(typeof(Widget), "", sp);
        var fromWs = factory.ResolveStorage(typeof(Widget), "   ", sp);

        fromEmpty.Should().Be(fromNull);
        fromWs.Should().Be(fromNull);
    }

    public class OtherEntity : Koan.Data.Core.Model.Entity
    {
        public string Label { get; set; } = "";
    }

    private static IServiceProvider BuildEmptySp()
    {
        return new ServiceCollection().BuildServiceProvider();
    }

    private static IServiceProvider BuildSpWithOptions(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        services.AddOptions();
        configure(services);
        return services.BuildServiceProvider();
    }

    private static IServiceProvider BuildSpWithSqlite()
    {
        var services = new ServiceCollection();
        services.AddOptions();
        services.Configure<SqliteOptions>(_ => { });
        return services.BuildServiceProvider();
    }
}
