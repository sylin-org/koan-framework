using Koan.AI.Catalog;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Initialization;
using Koan.AI.Routing;
using Koan.Core.Nodes;

namespace Koan.AI.Resolution;

/// <summary>
/// Resolves the adapter behind a verb: an explicit or scoped source is required and never weakened to another
/// source; without one the election record names the source, and a verb whose record names none fails with the
/// record's reason and correction. The adapter is the named source's slot's, checked by the verb's interface.
/// </summary>
internal static class ProtocolAdapterResolver
{
    /// <param name="graph">The host's graph, whose slots are the sources.</param>
    /// <param name="election">The host's election record.</param>
    /// <param name="verb">The verb being resolved.</param>
    /// <param name="source">The explicit source, else the scoped one, as merged by the caller; null when none is in play.</param>
    public static TAdapter Resolve<TAdapter>(AdapterGraph graph, AiElection election, AiVerb verb, string? source)
        where TAdapter : class, IAiProvider
    {
        if (!string.IsNullOrWhiteSpace(source)) return FromSource<TAdapter>(graph, verb, source);

        var elected = election.For(verb);
        if (elected.Source is null) throw NoSource(elected, typeof(TAdapter).Name);
        return FromSource<TAdapter>(graph, verb, elected.Source);
    }

    /// <summary>The adapter the same rules resolve, or false when they resolve none.</summary>
    public static bool TryResolve<TAdapter>(
        AdapterGraph graph, AiElection election, AiVerb verb, string? source, out TAdapter? adapter)
        where TAdapter : class, IAiProvider
    {
        var name = string.IsNullOrWhiteSpace(source) ? election.For(verb).Source : source.Trim();
        adapter = name is not null && AiSourceSlot.Of(graph, name) is { Provider: TAdapter typed } &&
                  AiSourceComposition.InterfaceOf(verb).IsInstanceOfType(typed)
            ? typed
            : null;
        return adapter is not null;
    }

    /// <summary>The failure of a verb whose record names no source: the record's reason and correction.</summary>
    internal static InvalidOperationException NoSource(AiElected elected, string? contract = null)
        => new($"No AI source serves {elected.Verb}{(contract is null ? "" : $" ({contract})")}: {elected.Why}" +
               (elected.Correction is { } correction ? $" {correction}" : string.Empty));

    /// <summary>The verb a capability name routes by: a verb's own name, or a capability or alias that belongs to one
    /// (<c>Embedding</c>, <c>Vision</c>, <c>Understand</c>, <c>Judge</c>); null when it names no verb.</summary>
    internal static AiVerb? VerbOf(string? capability)
    {
        if (string.IsNullOrWhiteSpace(capability)) return null;
        var trimmed = capability.Trim();
        if (!char.IsDigit(trimmed[0]) && Enum.TryParse<AiVerb>(trimmed, ignoreCase: true, out var verb)) return verb;

        var normalized = AiCapabilityAliases.Normalize(trimmed);
        return normalized switch
        {
            AiCapability.Chat or AiCapability.JsonSchema or AiCapability.Tools or AiCapability.Vision
                or AiCapability.Streaming or AiCapability.AudioIn or AiCapability.PdfIn => AiVerb.Chat,
            "Embedding" or AiCapability.Embed or AiCapability.BatchEmbed => AiVerb.Embed,
            _ when !char.IsDigit(normalized[0]) && Enum.TryParse<AiVerb>(normalized, ignoreCase: true, out var named) => named,
            _ => null
        };
    }

    /// <summary>The verb of <paramref name="capability"/>, or an error naming it.</summary>
    internal static AiVerb Verb(string capability)
        => VerbOf(capability) ?? throw new ArgumentException(
            $"'{capability}' names no AI verb. Name one of: {string.Join(", ", Enum.GetNames<AiVerb>())}.", nameof(capability));

    /// <summary>The ids of the sources whose adapter carries <paramref name="verb"/>.</summary>
    internal static IReadOnlyList<string> Offering(AdapterGraph graph, AiVerb verb)
    {
        var contract = AiSourceComposition.InterfaceOf(verb);
        return AiSourceSlot.All(graph)
            .Where(slot => contract.IsInstanceOfType(slot.Provider))
            .Select(static slot => slot.Provider.Id)
            .ToArray();
    }

    private static TAdapter FromSource<TAdapter>(AdapterGraph graph, AiVerb verb, string sourceHint)
        where TAdapter : class, IAiProvider
    {
        var name = sourceHint.Trim();
        if (AiSourceSlot.Of(graph, name) is not { } slot)
        {
            throw new InvalidOperationException(
                $"Source '{name}' not found. Usable sources for capability '{verb}': {Choices(Offering(graph, verb))}");
        }

        if (slot.Provider is TAdapter typed && AiSourceComposition.InterfaceOf(verb).IsInstanceOfType(typed))
            return typed;

        throw new InvalidOperationException(
            $"Source '{name}' does not support capability '{verb}'. Usable sources: {Choices(Offering(graph, verb))}");
    }

    private static string Choices(IEnumerable<string> choices)
    {
        var values = choices.ToArray();
        return values.Length == 0 ? "(none)" : string.Join(", ", values);
    }
}
