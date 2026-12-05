using AwesomeAssertions;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Connector.Postgres;
using Koan.Data.Relational.Npgsql;
using Xunit;

namespace Koan.Data.Relational.Tests.Connectors;

public sealed class NpgsqlWriteCapabilitiesSpec
{
    /// <summary>
    /// NK-057: PostgreSQL implements and declares insert-only and conditional delete, which owner-stamped HTTP creates
    /// and guarded deletes require. The live proof is PostgresInsertOnlySpec, which needs a server.
    /// </summary>
    [Fact]
    public void Postgres_declares_insert_only_and_conditional_delete()
    {
        typeof(IInsertOnlyRepository<Probe, string>).IsAssignableFrom(typeof(NpgsqlRepository<Probe, string>)).Should().BeTrue();
        typeof(IConditionalDeleteRepository<Probe, string>).IsAssignableFrom(typeof(NpgsqlRepository<Probe, string>)).Should().BeTrue();
        var claims = DataClaimSet.For("postgres", new PostgresProvider().DescribeClaims);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteInsertOnly);
        claims.Capabilities.Should().Contain(DataCapabilityIds.WriteConditionalDelete);
    }

    public sealed class Probe : IEntity<string>
    {
        public string Id { get; set; } = "";
    }
}
