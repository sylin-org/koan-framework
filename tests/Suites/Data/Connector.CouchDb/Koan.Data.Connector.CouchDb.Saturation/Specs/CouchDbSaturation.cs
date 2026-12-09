using Koan.Data.Connector.CouchDb.Tests;
using Koan.Data.AdapterSurface.TestKit;

namespace Koan.Data.Connector.CouchDb.Saturation.Specs;

/// <summary>
/// CouchDb at real size (TEST-0004 Saturation tier): the shared kit's volume specs on this adapter's backend. The
/// adapter's Contract suite proves the same boundaries at minimal cardinality.
/// </summary>
public sealed class CouchDbSaturation(CouchDbFixture fixture, ITestOutputHelper output)
    : DataAdapterSaturation<CouchDbFixture>(fixture, output);
