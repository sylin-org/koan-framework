using Koan.AI.Catalog;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;

namespace Koan.AI.Limits;

/// <summary>
/// The capability names of a provider, derived from the interfaces it implements and the limits it states
/// (consultant ruling 2026-12-03). A projection only, for facts, explanation and the source map: no adapter declares
/// a name, and routing reads interfaces and limits, never these names.
/// </summary>
public static class AiCapabilities
{
    /// <summary>The capability names <paramref name="provider"/> has with its profile's default limits.</summary>
    public static IReadOnlySet<string> Of(IAiProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        return Derive(provider.GetType(), provider.Ai.DefaultLimits, provider.ModelManager is not null);
    }

    /// <summary>The capability names <paramref name="source"/> has for <paramref name="model"/> (its default model when
    /// null), with the limits its catalog states.</summary>
    public static IReadOnlySet<string> Of(AiSourceSlot source, string? model = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        return Derive(source.Provider.GetType(), AiLimits.Of(source, model), source.Provider.ModelManager is not null);
    }

    /// <summary>Whether <paramref name="provider"/> has the capability named <paramref name="capability"/>.</summary>
    public static bool Has(IAiProvider provider, string capability) => Of(provider).Contains(capability);

    private static HashSet<string> Derive(Type type, AiModelLimits limits, bool managesModels)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (Is<IChat>(type))
        {
            names.Add(AiCapability.Chat);
            if (limits.Sees) names.Add(AiCapability.Vision);
            if (limits.Hears) names.Add(AiCapability.AudioIn);
            if (limits.Reads) names.Add(AiCapability.PdfIn);
        }

        if (Is<IChatStream>(type)) names.Add(AiCapability.Streaming);
        if (Is<IToolCalls>(type) && limits.CallsTools) names.Add(AiCapability.Tools);
        if (Is<INativeSchema>(type) && limits.Constrains) names.Add(AiCapability.JsonSchema);

        if (Is<IEmbed>(type))
        {
            names.Add(AiCapability.Embed);
            if (limits.MaxBatch is > 1) names.Add(AiCapability.BatchEmbed);
        }

        if (Is<IImagine>(type)) names.Add(AiCapability.Imagine);
        if (Is<IEdit>(type)) names.Add(AiCapability.Edit);
        if (Is<ITranscribe>(type)) names.Add(AiCapability.Transcribe);
        if (Is<ISpeak>(type)) names.Add(AiCapability.Speak);
        if (Is<IRerank>(type)) names.Add(AiCapability.Rerank);
        if (Is<IEvaluate>(type)) names.Add(AiCapability.Evaluate);
        if (Is<IOcr>(type)) names.Add(AiCapability.Ocr);
        if (Is<IRender>(type)) names.Add(AiCapability.Render);

        if (managesModels)
        {
            names.Add(AiCapability.Pull);
            names.Add(AiCapability.ModelRemove);
        }

        return names;
    }

    private static bool Is<TInterface>(Type type) => typeof(TInterface).IsAssignableFrom(type);
}
