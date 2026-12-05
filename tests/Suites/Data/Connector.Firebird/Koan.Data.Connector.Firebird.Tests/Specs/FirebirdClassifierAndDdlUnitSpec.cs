using Koan.Core.Capabilities;
using Koan.Data.Abstractions.Capabilities;
using Koan.Core.Failures;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Connector.Firebird.Initialization;
using Koan.Data.Connector.Firebird.Runtime;
using Koan.Data.Relational.Orchestration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.Firebird.Tests.Specs;

public sealed class FirebirdClassifierAndDdlUnitSpec
{
    [Fact]
    public void FailureClassifier_recognizes_firebird_duplicate_codes_and_registers_via_module()
    {
        FirebirdFailureClassifier.IsDuplicateCode(335544665).Should().BeTrue();
        FirebirdFailureClassifier.IsDuplicateCode(335544349).Should().BeTrue();
        FirebirdFailureClassifier.IsDuplicateCode(335544344).Should().BeFalse();

        var failure = FirebirdFailureClassifier.UniqueConflict();
        failure.Code.Should().Be(UniqueValueConflictException.FailureCode);
        failure.Kind.Should().Be(AdapterFailureKind.Conflict);
        failure.DataKind.Should().Be(DataFailureKind.UniqueConflict);
        failure.CommitOutcome.Should().Be(DataCommitOutcome.NotCommitted);
        failure.Retry.Should().Be(DataRetryDisposition.Never);
        failure.Replay.Should().Be(DataReplayDisposition.Never);

        var classifier = new FirebirdFailureClassifier();
        classifier.TryClassify(
                new InvalidOperationException("violation"),
                new DataFailureContext("firebird", "Default", "upsert", DataOperationEffect.Write, Dispatched: true, CommitBoundaryCrossed: false),
                out _)
            .Should().BeFalse();

        var services = new ServiceCollection();
        new FirebirdModule().Register(services);
        using var provider = services.BuildServiceProvider();
        provider.GetServices<IDataFailureClassifier>().Should().ContainSingle(c => c is FirebirdFailureClassifier);
    }

    [Fact]
    public void StoreFeatures_and_DdlExecutor_support_shadow_indexes_and_fit_63_byte_names()
    {
        FirebirdStoreFeatures.Instance.SupportsMappedIndexes.Should().BeTrue();
        FirebirdStoreFeatures.Instance.SupportsRewriteFreeExpressionIndexes.Should().BeTrue();
        FirebirdStoreFeatures.Instance.SupportsManagedFieldIndexParts.Should().BeTrue();

        var longA = new string('x', 70) + "_a";
        var longB = new string('x', 70) + "_b";
        var indexA = new RelationalIndexDefinition(longA, [new RelationalIndexPart(new PhysicalPath("Json", "Email"), typeof(string), "s")], unique: true, primary: false, ttl: false, rewriteFree: true);
        var indexB = new RelationalIndexDefinition(longB, [new RelationalIndexPart(new PhysicalPath("Json", "Email"), typeof(string), "s")], unique: true, primary: false, ttl: false, rewriteFree: true);

        var fittedA = FirebirdDdlExecutor.IndexName(indexA);
        var fittedB = FirebirdDdlExecutor.IndexName(indexB);

        fittedA.Length.Should().BeLessThanOrEqualTo(Infrastructure.Constants.MaxIdentifierBytes);
        fittedB.Length.Should().BeLessThanOrEqualTo(Infrastructure.Constants.MaxIdentifierBytes);
        fittedA.Should().NotBe(fittedB);
    }

    [Fact]
    public void DdlExecutor_sizes_indexed_string_shadow_columns_at_512_and_refuses_multi_segment_paths()
    {
        FirebirdDdlExecutor.StoreTypeOf(typeof(string), identity: false, structured: false, indexed: true)
            .Should().Be("VARCHAR(512)");
        FirebirdDdlExecutor.StoreTypeOf(typeof(string), identity: false, structured: false, indexed: false)
            .Should().Be("VARCHAR(8191)");
        FirebirdDdlExecutor.StoreTypeOf(typeof(string), identity: true, structured: false, indexed: true)
            .Should().Be("VARCHAR(255)");

        var table = new RelationalTableDefinition("koan.fdb", "Probe", [
            new RelationalColumnDefinition("Id", typeof(string), IsIdentity: true)
        ], ["Id"]);

        FirebirdDdlExecutor.ColumnFor(table, new RelationalIndexPart(new PhysicalPath("Json", "Email"), typeof(string), "s"))
            .Should().Be("\"Email\"");

        var multiSegment = () => FirebirdDdlExecutor.ColumnFor(
            table,
            new RelationalIndexPart(new PhysicalPath("Json", "Address", "City"), typeof(string), "s"));
        multiSegment.Should().Throw<NotSupportedException>();
    }

    [Fact]
    public void Features_advertise_provider_bounded_paging_conditional_delete_insert_only_and_transactions()
    {
        var claims = Koan.Data.Abstractions.DataClaimSet.For("firebird", FirebirdFeatures.Declare);

        claims.Capabilities.Should().Contain(DataCapabilityIds.QueryProviderBoundedPaging);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteConditionalDelete);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteInsertOnly);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteAtomicCommit);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteHeldTransaction);
    }
}
