using Koan.Core.Capabilities;
using Koan.Core.Failures;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.Firebird.Initialization;
using Koan.Data.Connector.Firebird.Runtime;
using Koan.Data.Core;
using Koan.Data.Relational;
using Koan.Data.Relational.Orchestration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.Firebird.Tests.Specs;

public sealed class FirebirdClassifierAndDdlUnitSpec
{
    [Fact]
    public void FailureMap_and_module_registration_follow_RL13_contract()
    {
        var services = new ServiceCollection();
        new FirebirdModule().Register(services);
        using var provider = services.BuildServiceProvider();
        provider.GetServices<IDataStoreFactory>().Should().ContainSingle(f => f is FirebirdProvider);
        provider.GetServices<IDataSourceNodeFactory>().Should().ContainSingle(f => f is FirebirdProvider);
        provider.GetServices<IRelationalConnector>().Should().ContainSingle(c => c is FirebirdConnector);

        var map = FirebirdProvider.FailureMapping;
        var unknown = map.Classify(new InvalidOperationException("violation"), out _);
        unknown.Kind.Should().Be(AdapterFailureKind.Unknown);
    }

    [Fact]
    public void StoreFeatures_and_Ddl_support_shadow_indexes_and_fit_63_byte_names()
    {
        var provider = new FirebirdProvider();
        provider.MaxDepth.Should().Be(1);
        ((IRelationalJsonPaths)provider).RewriteFreeIndexes.Should().BeTrue();
        provider.IndexesManagedFields.Should().BeTrue();

        var longA = new string('x', 70) + "_a";
        var longB = new string('x', 70) + "_b";

        var fittedA = Koan.Data.Core.Naming.StorageNameGenerator.IssueIndexName("Probe", longA, ["Email"], unique: true, provider.Names).Value;
        var fittedB = Koan.Data.Core.Naming.StorageNameGenerator.IssueIndexName("Probe", longB, ["Email"], unique: true, provider.Names).Value;

        fittedA.Length.Should().BeLessThanOrEqualTo(Infrastructure.Constants.MaxIdentifierBytes);
        fittedB.Length.Should().BeLessThanOrEqualTo(Infrastructure.Constants.MaxIdentifierBytes);
        fittedA.Should().NotBe(fittedB);
    }

    [Fact]
    public void Ddl_sizes_indexed_string_shadow_columns_at_512_and_refuses_multi_segment_paths()
    {
        var provider = new FirebirdProvider();
        provider.StoreType(new RelationalColumnDefinition("Email", typeof(string), IsIndexed: true))
            .Should().Be("VARCHAR(512)");
        provider.StoreType(new RelationalColumnDefinition("Note", typeof(string), IsIndexed: false))
            .Should().Be("VARCHAR(8191)");
        provider.StoreType(new RelationalColumnDefinition("Id", typeof(string), IsIdentity: true, IsIndexed: true))
            .Should().Be("VARCHAR(255)");
        provider.StoreType(new RelationalColumnDefinition("__koan_tenant", typeof(string)))
            .Should().Be("VARCHAR(255)");

        var table = new RelationalTableDefinition("main", "Probe", [
            new RelationalColumnDefinition("Id", typeof(string), IsIdentity: true)
        ], ["Id"]);

        FirebirdProvider.ColumnFor(table, new RelationalIndexPart(new PhysicalPath("Json", "Email"), typeof(string), "s"))
            .Should().Be("\"Email\"");

        var multiSegment = () => FirebirdProvider.ColumnFor(
            table,
            new RelationalIndexPart(new PhysicalPath("Json", "Address", "City"), typeof(string), "s"));
        multiSegment.Should().Throw<NotSupportedException>();
    }

    [Fact]
    public void Features_advertise_provider_bounded_paging_conditional_delete_insert_only_and_transactions()
    {
        var claims = Koan.Data.Abstractions.DataClaimSet.For("firebird", new FirebirdProvider().DescribeClaims);

        claims.Capabilities.Should().Contain(DataCapabilityIds.QueryProviderBoundedPaging);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteConditionalDelete);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteInsertOnly);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteAtomicCommit);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteHeldTransaction);
    }
}
