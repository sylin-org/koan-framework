using System.Collections.Generic;
using Koan.Data.AdapterSurface.TestKit;

namespace Koan.Data.Connector.InMemory.Tests.Specs;

/// <summary>
/// InMemory's AODB conformance suite (ARCH-0103 §6 / P5) is the byte-faithful convergence oracle. It proves the
/// primitive path realizes all three AODB modes on InMemory and declares the tokens. The two routed
/// conformance sources isolate purely by source key (the in-memory store keys by source/root/container).
/// </summary>
public sealed class InMemoryAodbConformanceSpec(InMemoryFixture fixture, ITestOutputHelper output)
    : AodbConformanceSpecsBase<InMemoryFixture>(fixture, output)
{
    protected override bool StreamsByPrimitiveScan => true;

    protected override IEnumerable<KeyValuePair<string, string?>> RoutedSourceSettings() => new Dictionary<string, string?>
    {
        ["Koan:Data:Sources:conformance_a:Adapter"] = "inmemory",
        ["Koan:Data:Sources:conformance_b:Adapter"] = "inmemory",
    };
}
