using AwesomeAssertions;
using Koan.Core.Failures;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.Postgres;
using Koan.Data.Relational;
using Koan.Data.Relational.Execution;
using Koan.Data.Relational.Npgsql.Runtime;
using Xunit;

namespace Koan.Data.Relational.Tests.Connectors;

public sealed class NpgsqlWriteCapabilitiesSpec
{
    /// <summary>
    /// NK-057 + RL8: PostgreSQL implements and declares insert-only, conditional delete, xmax mutation outcome,
    /// advisory hold lock, savepoints, array set parameters, full-text, and database creation on <see cref="RelationalStore{TEntity, TKey}"/>.
    /// </summary>
    [Fact]
    public void Postgres_declares_write_and_npgsql_sublayer_capabilities_and_sqlstate_failures()
    {
        typeof(IInsertOnly<Probe, string>).IsAssignableFrom(typeof(RelationalStore<Probe, string>)).Should().BeTrue();
        typeof(IConditionalRemove<string>).IsAssignableFrom(typeof(RelationalStore<Probe, string>)).Should().BeTrue();

        var provider = new PostgresProvider();
        provider.Should().BeAssignableTo<IRelationalHoldLock>();
        provider.Should().BeAssignableTo<IRelationalSavepoints>();
        provider.Should().BeAssignableTo<IRelationalSetParameter>();
        provider.Should().BeAssignableTo<IRelationalJsonPaths>();
        provider.Should().BeAssignableTo<IRelationalFastClear>();
        provider.Should().BeAssignableTo<IRelationalDatabaseCreation>();
        provider.Should().BeAssignableTo<IRelationalMutationOutcome>();
        provider.Should().BeAssignableTo<IRelationalFullText>();
        ((IRelationalMutationOutcome)provider).OutcomeClause.Should().Be("(xmax = 0)");

        var claims = DataClaimSet.For("postgres", provider.DescribeClaims);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteInsertOnly);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteConditionalDelete);
        claims.Capabilities.Should().Contain(DataCapabilityIds.QueryLexical);

        var map = NpgsqlDialectHelper.Failures;
        map.Classify("23505").Should().Be(new FailureMeaning(AdapterFailureKind.Conflict, DataFailureKind.UniqueConflict));
        map.Classify("40001").Should().Be(new FailureMeaning(AdapterFailureKind.Transient));
        map.Classify("40P01").Should().Be(new FailureMeaning(AdapterFailureKind.Transient));
        map.Classify("28P01").Should().Be(new FailureMeaning(AdapterFailureKind.Unauthenticated));
        map.Classify("3D000").Should().Be(new FailureMeaning(AdapterFailureKind.NotFound));
        map.Classify("08006").Should().Be(new FailureMeaning(AdapterFailureKind.Unreachable));
    }

    public sealed class Probe : IEntity<string>
    {
        public string Id { get; set; } = "";
    }
}
