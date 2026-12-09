using Koan.Data.Connector.MySql.Tests;
using Koan.Data.AdapterSurface.TestKit;

namespace Koan.Data.Connector.MySql.Saturation.Specs;

/// <summary>
/// MySql at real size (TEST-0004 Saturation tier): the shared kit's volume specs on this adapter's backend. The
/// adapter's Contract suite proves the same boundaries at minimal cardinality.
/// </summary>
public sealed class MySqlSaturation(MySqlFixture fixture, ITestOutputHelper output)
    : DataAdapterSaturation<MySqlFixture>(fixture, output);
