using Koan.Core.Capabilities;
using Koan.Core.Failures;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.MySql.Initialization;
using Koan.Data.Relational.Orchestration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.MySql.Tests.Specs;

public sealed class MySqlClassifierAndDdlUnitSpec
{
    [Fact]
    public void FailureMap_recognizes_mysql_1062_transient_and_connection_codes()
    {
        var map = new MySqlProvider().Store.Failures!;

        var conflict = map.Classify(MySqlProvider.DuplicateEntry);
        conflict.Kind.Should().Be(AdapterFailureKind.Conflict);
        conflict.FamilyKind.Should().Be(DataFailureKind.UniqueConflict);

        map.Classify(1213).Kind.Should().Be(AdapterFailureKind.Transient);
        map.Classify(1045).Kind.Should().Be(AdapterFailureKind.Unauthenticated);
        map.Classify(1049).Kind.Should().Be(AdapterFailureKind.NotFound);
        map.Classify(2003).Kind.Should().Be(AdapterFailureKind.Unreachable);
        map.Classify(1063).Kind.Should().Be(AdapterFailureKind.Unknown);

        var services = new ServiceCollection();
        new MySqlModule().Register(services);
        using var provider = services.BuildServiceProvider();
        provider.GetServices<IDataStoreFactory>().Should().ContainSingle(f => f is MySqlProvider);
    }

    [Fact]
    public void Provider_fits_long_index_names_to_64_bytes()
    {
        var provider = new MySqlProvider();
        var longA = new string('a', 70) + "_first";
        var longB = new string('a', 70) + "_second";

        var fittedA = Koan.Data.Core.Naming.StorageNameGenerator.IssueIndexName("Probe", longA, ["Email"], unique: true, provider.Names).Value;
        var fittedB = Koan.Data.Core.Naming.StorageNameGenerator.IssueIndexName("Probe", longB, ["Email"], unique: true, provider.Names).Value;

        fittedA.Length.Should().BeLessThanOrEqualTo(64);
        fittedB.Length.Should().BeLessThanOrEqualTo(64);
        fittedA.Should().NotBe(fittedB);
    }

    [Fact]
    public void Provider_sizes_unique_projected_strings_without_prefix_and_refuses_unique_longblob()
    {
        var uniquePath = new PhysicalPath("Json", nameof(UniqueProbe.Email));
        var nonUniquePath = new PhysicalPath("Json", nameof(UniqueProbe.Label));
        var blobPath = new PhysicalPath("Json", nameof(UniqueProbe.Payload));

        var emailCol = new RelationalColumnDefinition(nameof(UniqueProbe.Email), typeof(string), IsProjected: true, ProjectedFrom: uniquePath);
        var labelCol = new RelationalColumnDefinition(nameof(UniqueProbe.Label), typeof(string), IsProjected: true, ProjectedFrom: nonUniquePath);
        var blobCol = new RelationalColumnDefinition(nameof(UniqueProbe.Payload), typeof(byte[]), IsProjected: true, ProjectedFrom: blobPath);
        var table = new RelationalTableDefinition("Koan", "UniqueProbe", [emailCol, labelCol, blobCol], ["Id"]);

        MySqlProvider.StoreTypeFor(emailCol, forceUniqueString: true)
            .Should().Be("varchar(512) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin");
        MySqlProvider.StoreTypeFor(labelCol).Should().Be("longtext");
        MySqlProvider.StoreTypeFor(blobCol).Should().Be("longblob");

        MySqlProvider.QuotedIndexPart(table, new RelationalIndexPart(uniquePath, typeof(string), "s"), unique: true)
            .Should().Be("`Email`");
        MySqlProvider.QuotedIndexPart(table, new RelationalIndexPart(nonUniquePath, typeof(string), "s"), unique: false)
            .Should().Be("`Label`(255)");
        MySqlProvider.QuotedIndexPart(table, new RelationalIndexPart(blobPath, typeof(byte[]), "b"), unique: false)
            .Should().Be("`Payload`(255)");

        var uniqueBlob = () => MySqlProvider.QuotedIndexPart(table, new RelationalIndexPart(blobPath, typeof(byte[]), "b"), unique: true);
        uniqueBlob.Should().Throw<NotSupportedException>();
    }

    [Fact]
    public void Features_advertise_conditional_delete_insert_only_and_transactions()
    {
        var claims = Koan.Data.Abstractions.DataClaimSet.For("mysql", new MySqlProvider().DescribeClaims);

        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteConditionalReplace);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteConditionalDelete);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteInsertOnly);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteAtomicCommit);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteHeldTransaction);
    }

    [Fact]
    public void Connector_resolves_64_char_unit_keys_and_enforces_found_rows()
    {
        var key1 = MySqlRelationalConnector.ResolveUnitKey("Server=localhost;Database=Koan;User ID=root");
        var key2 = MySqlRelationalConnector.ResolveUnitKey("mysql://root@localhost:3306/Koan");

        key1.Length.Should().BeLessThanOrEqualTo(64);
        key1.Should().Be(key2);

        MySqlRelationalConnector.Build("Server=localhost;Database=Koan;User ID=root;UseAffectedRows=true")
            .UseAffectedRows.Should().BeFalse();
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
