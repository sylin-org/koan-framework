namespace Koan.Data.Abstractions.Diagnostics;

/// <summary>How much a schema investigation finding matters (DATA-0183).</summary>
public enum SchemaFindingSeverity
{
    /// <summary>A fact worth knowing; nothing is degraded.</summary>
    Info = 0,

    /// <summary>The binding works with a reduced guarantee.</summary>
    Warning = 1,

    /// <summary>Koan refuses the binding or the operation it names.</summary>
    Refusal = 2
}
