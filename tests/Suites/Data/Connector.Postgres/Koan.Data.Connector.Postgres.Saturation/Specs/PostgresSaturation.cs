using Koan.Data.AdapterSurface.TestKit;

namespace Koan.Data.Connector.Postgres.Saturation.Specs;

/// <summary>
/// Postgres at real size (TEST-0004 Saturation tier): the shared kit's volume specs on this adapter's backend. The
/// adapter's Contract suite proves the same boundaries at minimal cardinality.
/// </summary>
public sealed class PostgresSaturation(PostgresFixture fixture, ITestOutputHelper output)
    : DataAdapterSaturation<PostgresFixture>(fixture, output);
