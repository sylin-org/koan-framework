using Koan.Core.Capabilities;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Capabilities;
using Koan.Core.Failures;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Connector.MySql.Initialization;
using Koan.Data.Connector.MySql.Runtime;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;

namespace Koan.Data.Connector.MySql.Tests.Specs;

public sealed class MySqlClassifierAndDdlUnitSpec
{
    [Fact]
    public void FailureClassifier_recognizes_mysql_1062_and_registers_via_module()
    {
        MySqlFailureClassifier.IsDuplicate(1062).Should().BeTrue();
        MySqlFailureClassifier.IsDuplicate(1063).Should().BeFalse();

        var failure = MySqlFailureClassifier.UniqueConflict();
        failure.Code.Should().Be(UniqueValueConflictException.FailureCode);
        failure.Kind.Should().Be(AdapterFailureKind.Conflict);
        failure.DataKind.Should().Be(DataFailureKind.UniqueConflict);
        failure.CommitOutcome.Should().Be(DataCommitOutcome.NotCommitted);
        failure.Retry.Should().Be(DataRetryDisposition.Never);
        failure.Replay.Should().Be(DataReplayDisposition.Never);

        var classifier = new MySqlFailureClassifier();
        classifier.TryClassify(
                new InvalidOperationException("duplicate"),
                new DataFailureContext("mysql", "Default", "upsert", DataOperationEffect.Write, Dispatched: true, CommitBoundaryCrossed: false),
                out _)
            .Should().BeFalse();

        var services = new ServiceCollection();
        new MySqlModule().Register(services);
        using var provider = services.BuildServiceProvider();
        provider.GetServices<IDataFailureClassifier>().Should().ContainSingle(c => c is MySqlFailureClassifier);
    }

    [Fact]
    public void DdlExecutor_fits_long_index_names_to_64_bytes()
    {
        var longA = new string('a', 70) + "_first";
        var longB = new string('a', 70) + "_second";
        var indexA = new RelationalIndexDefinition(longA, [new RelationalIndexPart(new PhysicalPath("Email"), typeof(string), "s")], unique: true, primary: false, ttl: false, rewriteFree: true);
        var indexB = new RelationalIndexDefinition(longB, [new RelationalIndexPart(new PhysicalPath("Email"), typeof(string), "s")], unique: true, primary: false, ttl: false, rewriteFree: true);

        var fittedA = MySqlDdlExecutor.IndexName(indexA);
        var fittedB = MySqlDdlExecutor.IndexName(indexB);

        fittedA.Length.Should().BeLessThanOrEqualTo(64);
        fittedB.Length.Should().BeLessThanOrEqualTo(64);
        fittedA.Should().NotBe(fittedB);
    }

    [Fact]
    public void DdlExecutor_sizes_unique_projected_strings_without_prefix_and_refuses_unique_longblob()
    {
        var mapping = RelationalManagedMapping.Compile<UniqueProbe>("Default", StorageAddress.From("Koan", "UniqueProbe"));
        using var connection = new MySqlConnection();
        var executor = new MySqlDdlExecutor(connection, new MySqlDialect(), mapping: mapping);

        var uniquePath = new PhysicalPath("Json", nameof(UniqueProbe.Email));
        var nonUniquePath = new PhysicalPath("Json", nameof(UniqueProbe.Label));
        var blobPath = new PhysicalPath("Json", nameof(UniqueProbe.Payload));

        var emailCol = new RelationalColumnDefinition(nameof(UniqueProbe.Email), typeof(string), IsProjected: true, ProjectedFrom: uniquePath);
        var labelCol = new RelationalColumnDefinition(nameof(UniqueProbe.Label), typeof(string), IsProjected: true, ProjectedFrom: nonUniquePath);
        var blobCol = new RelationalColumnDefinition(nameof(UniqueProbe.Payload), typeof(byte[]), IsProjected: true, ProjectedFrom: blobPath);
        var table = new RelationalTableDefinition("Koan", "UniqueProbe", [emailCol, labelCol, blobCol], ["Id"]);

        executor.StoreType(emailCol).Should().Be("varchar(512) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin");
        executor.StoreType(labelCol).Should().Be("longtext");
        executor.StoreType(blobCol).Should().Be("longblob");

        executor.Quoted(table, new RelationalIndexPart(uniquePath, typeof(string), "s"), unique: true)
            .Should().Be("`Email`");
        executor.Quoted(table, new RelationalIndexPart(nonUniquePath, typeof(string), "s"), unique: false)
            .Should().Be("`Label`(255)");
        executor.Quoted(table, new RelationalIndexPart(blobPath, typeof(byte[]), "b"), unique: false)
            .Should().Be("`Payload`(255)");

        var uniqueBlob = () => executor.Quoted(table, new RelationalIndexPart(blobPath, typeof(byte[]), "b"), unique: true);
        uniqueBlob.Should().Throw<NotSupportedException>();
    }

    [Fact]
    public void Features_advertise_conditional_delete_insert_only_and_transactions()
    {
        var caps = new CapabilitySet("mysql");
        MySqlFeatures.Describe(caps, conditionalReplace: true);

        caps.Has(DataCaps.Write.ConditionalReplace).Should().BeTrue();
        caps.Has(DataCaps.Write.ConditionalDelete).Should().BeTrue();
        caps.Has(DataCaps.Write.InsertOnly).Should().BeTrue();
        caps.Has(DataCaps.Write.AtomicCommit).Should().BeTrue();
        caps.Has(DataCaps.Write.HeldTransaction).Should().BeTrue();

        var affectedRowsCaps = new CapabilitySet("mysql-affected");
        MySqlFeatures.Describe(affectedRowsCaps, conditionalReplace: false);
        affectedRowsCaps.Has(DataCaps.Write.ConditionalReplace).Should().BeFalse();
        affectedRowsCaps.Has(DataCaps.Write.ConditionalDelete).Should().BeTrue();
        affectedRowsCaps.Has(DataCaps.Write.InsertOnly).Should().BeTrue();
    }

    [Fact]
    public void TransactionDriver_resolves_64_char_unit_keys()
    {
        var driver = new MySqlTransactionDriver();
        var key1 = driver.ResolveUnitKey("Server=localhost;Database=Koan;User ID=root", "Default");
        var key2 = driver.ResolveUnitKey("mysql://root@localhost:3306/Koan", "Other");

        key1.Length.Should().BeLessThanOrEqualTo(64);
        key1.Should().Be(key2);
    }

    private sealed class UniqueProbe : Entity
    {
        [Index(Unique = true)]
        public string Email { get; set; } = string.Empty;

        [Index]
        public string Label { get; set; } = string.Empty;

        public byte[] Payload { get; set; } = [];
    }
}
