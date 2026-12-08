using System.Collections.Generic;
using Koan.Core.Providers;

namespace Koan.Testing.Integration;

/// <summary>
/// The test hosts' store posture (owner decision O7). Every test host elects a memory-resident store by default when the
/// suite references one, through core's election posture (<c>Koan:Election:Residency</c>): a host that starts on InMemory
/// readies no tables and starts in well under a second. A spec that names a store keeps it, because the posture shapes
/// automatic election only. These settings are the one-verb choices a spec passes to <c>WithSettings</c>.
/// </summary>
public static class KoanTestStores
{
    /// <summary>Core's posture key.</summary>
    public const string ResidencyKey = ElectionResidency.Key;

    /// <summary>The test hosts' default posture.</summary>
    public const string Memory = ElectionResidency.Memory;

    /// <summary>Elect as an application does: the highest-priority referenced connector, with no memory preference.</summary>
    public static IReadOnlyList<KeyValuePair<string, string?>> Durable { get; } =
    [
        new(ResidencyKey, ElectionResidency.Durable),
    ];

    /// <summary>
    /// SQLite in memory as the default store, for a spec that tests SQL paths. The SQLite connector names an in-memory
    /// database per host and source, so two hosts never share it. The suite must reference the SQLite connector.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string?>> SqliteInMemory { get; } =
    [
        new("Koan:Data:Sources:Default:Adapter", "sqlite"),
        new("Koan:Data:Sources:Default:ConnectionString", "Data Source=:memory:"),
    ];
}
