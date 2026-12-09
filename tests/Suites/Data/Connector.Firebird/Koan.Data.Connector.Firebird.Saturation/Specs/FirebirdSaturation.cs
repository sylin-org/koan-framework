using Koan.Data.AdapterSurface.TestKit;
using Koan.Data.Connector.Firebird.Tests;

namespace Koan.Data.Connector.Firebird.Saturation.Specs;

/// <summary>
/// Firebird at real size (TEST-0004 Saturation tier): the shared kit's volume specs on this adapter's backend. The
/// adapter's Contract suite proves the same boundaries at minimal cardinality.
/// </summary>
public sealed class FirebirdSaturation(FirebirdFixture fixture, ITestOutputHelper output)
    : DataAdapterSaturation<FirebirdFixture>(fixture, output);
