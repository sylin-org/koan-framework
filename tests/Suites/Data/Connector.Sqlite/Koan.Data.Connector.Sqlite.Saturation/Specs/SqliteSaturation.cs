using Koan.Data.AdapterSurface.TestKit;

namespace Koan.Data.Connector.Sqlite.Saturation.Specs;

/// <summary>
/// Sqlite at real size (TEST-0004 Saturation tier): the shared kit's volume specs on this adapter's backend. The
/// adapter's Contract suite proves the same boundaries at minimal cardinality.
/// </summary>
public sealed class SqliteSaturation(SqliteFixture fixture, ITestOutputHelper output)
    : DataAdapterSaturation<SqliteFixture>(fixture, output);
