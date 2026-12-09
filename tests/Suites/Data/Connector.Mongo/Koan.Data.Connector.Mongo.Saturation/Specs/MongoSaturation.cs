using Koan.Data.AdapterSurface.TestKit;

namespace Koan.Data.Connector.Mongo.Saturation.Specs;

/// <summary>
/// Mongo at real size (TEST-0004 Saturation tier): the shared kit's volume specs on this adapter's backend. The
/// adapter's Contract suite proves the same boundaries at minimal cardinality.
/// </summary>
public sealed class MongoSaturation(MongoFixture fixture, ITestOutputHelper output)
    : DataAdapterSaturation<MongoFixture>(fixture, output);
