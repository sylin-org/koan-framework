using Koan.Data.AdapterSurface.TestKit;

namespace Koan.Data.Connector.SqlServer.Saturation.Specs;

/// <summary>
/// SqlServer at real size (TEST-0004 Saturation tier): the shared kit's volume specs on this adapter's backend. The
/// adapter's Contract suite proves the same boundaries at minimal cardinality.
/// </summary>
public sealed class SqlServerSaturation(SqlServerFixture fixture, ITestOutputHelper output)
    : DataAdapterSaturation<SqlServerFixture>(fixture, output);
