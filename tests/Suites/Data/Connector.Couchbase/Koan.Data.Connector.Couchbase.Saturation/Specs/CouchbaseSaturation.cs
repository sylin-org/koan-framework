using Koan.Data.AdapterSurface.TestKit;

namespace Koan.Data.Connector.Couchbase.Saturation.Specs;

/// <summary>
/// Couchbase at real size (TEST-0004 Saturation tier): the shared kit's volume specs on this adapter's backend. The
/// adapter's Contract suite proves the same boundaries at minimal cardinality.
/// </summary>
public sealed class CouchbaseSaturation(CouchbaseFixture fixture, ITestOutputHelper output)
    : DataAdapterSaturation<CouchbaseFixture>(fixture, output);
