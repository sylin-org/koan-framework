using Koan.Data.AdapterSurface.TestKit;

namespace Koan.Data.Connector.DuckDb.Saturation.Specs;

/// <summary>
/// DuckDb at real size (TEST-0004 Saturation tier): the shared kit's volume specs on this adapter's backend. The
/// adapter's Contract suite proves the same boundaries at minimal cardinality.
/// </summary>
public sealed class DuckDbSaturation(DuckDbFixture fixture, ITestOutputHelper output)
    : DataAdapterSaturation<DuckDbFixture>(fixture, output);
