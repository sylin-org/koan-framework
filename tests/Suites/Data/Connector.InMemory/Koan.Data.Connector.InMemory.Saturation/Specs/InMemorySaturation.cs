using Koan.Data.AdapterSurface.TestKit;

namespace Koan.Data.Connector.InMemory.Saturation.Specs;

/// <summary>
/// InMemory at real size (TEST-0004 Saturation tier): the shared kit's volume specs on this adapter's backend. The
/// adapter's Contract suite proves the same boundaries at minimal cardinality.
/// </summary>
public sealed class InMemorySaturation(InMemoryFixture fixture, ITestOutputHelper output)
    : DataAdapterSaturation<InMemoryFixture>(fixture, output);
