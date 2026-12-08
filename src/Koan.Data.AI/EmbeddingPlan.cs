using System.Diagnostics.CodeAnalysis;
using Koan.Core.Composition;
using Koan.Data.AI.Attributes;
using Koan.Data.AI.Initialization;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.AI;

/// <summary>
/// The <c>[Embedding]</c> Entities one host composed: those its Entity discovery found, plus any its composition
/// declared with <c>koan.Data.Embedding&lt;TEntity&gt;()</c>. Each host owns its own plan, so an Entity one host
/// embeds is never hooked, queued or probed by another.
/// </summary>
/// <remarks>
/// An Entity joins the plan only while its host composes, so once the host is built the plan is a fixed set. The
/// embedding facts read from the attribute (<see cref="EmbeddingMetadata"/>) are immutable type facts and stay
/// process-wide.
/// </remarks>
public sealed class EmbeddingPlan
{
    private readonly ComposedTypeSet _types = new(static type => EmbeddingMetadata.Resolve(type).Async);

    internal EmbeddingPlan() { }

    /// <summary>Every <c>[Embedding]</c> Entity the host composed.</summary>
    public IReadOnlyList<Type> Types => _types.All;

    /// <summary>The composed Entities that embed through the background queue (<c>[Embedding(Async = true)]</c>).</summary>
    public IReadOnlyList<Type> AsyncTypes => _types.Async;

    /// <summary>The plan of the host <paramref name="services"/> composes, attached on first use.</summary>
    internal static EmbeddingPlan Of(IServiceCollection services)
        => KoanCompositionScope.Attach(services, static () => new EmbeddingPlan());

    /// <summary>
    /// Joins <paramref name="entityType"/> to the plan of the host being composed, once: it validates the Entity, closes
    /// its embedding lifecycle hook in that host and contributes its derived vector space. Only an open composition
    /// accepts it.
    /// </summary>
    [RequiresUnreferencedCode("Embedding hooks close generic registrations over the Entity type.")]
    [RequiresDynamicCode("Embedding hooks close generic registrations over the Entity type.")]
    internal static void Include(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicMethods)] Type entityType)
    {
        var operation = $"{entityType.Name} embedding";
        var plan = KoanCompositionScope.Declare(operation, static () => new EmbeddingPlan());
        if (plan._types.Contains(entityType)) return;

        if (!entityType.IsDefined(typeof(EmbeddingAttribute), inherit: true))
            throw new InvalidOperationException(
                $"{entityType.Name} declares no [Embedding] or [Embed]. The attribute carries the embedding configuration; " +
                "declare it on the Entity before including the Entity in a host's embedding plan.");

        var services = KoanCompositionScope.RequireServices(operation);
        var metadata = EmbeddingMetadata.Resolve(entityType);
        if (metadata.LifecycleEnabled)
        {
            DataAiModule.RegisterEmbeddingHooks(entityType);
        }

        // Reference = Intent: an Entity that declared its embedding model and width has said everything a vector space
        // needs, so contribute one rather than making the application restate it. An explicit declaration outranks it.
        DataAiModule.DeclareDerivedVectorSpace(services, entityType, metadata);
        plan._types.Add(entityType);
    }
}
