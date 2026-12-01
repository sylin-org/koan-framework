using Koan.Data.Abstractions.Sources;

namespace Koan.Data.Core.Execution;

/// <summary>Internal first-boundary source-policy gate used before deferring an Entity operation.</summary>
internal interface IDataOperationGate
{
    void Demand(DataOperationEffect effect, string operation);

    /// <summary>
    /// Everything the first operation of <paramref name="effect"/> would refuse before it reached the store, asked
    /// without doing it (NK-250): source policy, the bound segmentation, the registered storage guards and, for a
    /// write under an active scope, the adapter's isolation capability.
    /// </summary>
    void Preflight(DataOperationEffect effect, string operation);

    /// <summary>
    /// The Entity's read-only overlay alone (DATA-0183 rule 3), asked before a read that precedes a write (Patch): a
    /// <c>[Storage(ReadOnly = true)]</c> Entity or a source <c>ReadOnly</c> key refuses here, while the source's
    /// <c>Access=ReadOnly</c> ceiling is left to the write itself, so a Patch of an absent row on such a source still
    /// returns null as it did before the overlay existed.
    /// </summary>
    void DemandOverlayWritable(string operation);
}
