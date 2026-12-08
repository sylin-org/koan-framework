using System.Diagnostics.CodeAnalysis;
using Koan.Core.Composition;
using Koan.Data.AI.Initialization;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.AI;

/// <summary>
/// The <c>[MediaAnalysis]</c> and <c>[Understand&lt;T&gt;]</c> Entities one host composed: those its Entity discovery
/// found, plus any its composition declared with <c>koan.Data.MediaAnalysis&lt;TEntity&gt;()</c>. Each host owns its
/// own plan, so an Entity one host analyses is never hooked or queued by another.
/// </summary>
/// <remarks>
/// An Entity joins the plan only while its host composes, so once the host is built the plan is a fixed set.
/// </remarks>
public sealed class MediaAnalysisPlan
{
    private readonly ComposedTypeSet _types = new(static type => MediaAnalysisMetadata.Resolve(type)?.Async == true);

    internal MediaAnalysisPlan() { }

    /// <summary>Every media-analysis Entity the host composed.</summary>
    public IReadOnlyList<Type> Types => _types.All;

    /// <summary>The composed Entities whose analysis runs through the background queue.</summary>
    public IReadOnlyList<Type> AsyncTypes => _types.Async;

    /// <summary>The plan of the host <paramref name="services"/> composes, attached on first use.</summary>
    internal static MediaAnalysisPlan Of(IServiceCollection services)
        => KoanCompositionScope.Attach(services, static () => new MediaAnalysisPlan());

    /// <summary>
    /// Joins <paramref name="entityType"/> to the plan of the host being composed, once: it validates the Entity and
    /// closes its media-analysis lifecycle hooks in that host. Only an open composition accepts it.
    /// </summary>
    [RequiresUnreferencedCode("Media analysis hooks close generic registrations over the Entity type.")]
    [RequiresDynamicCode("Media analysis hooks close generic registrations over the Entity type.")]
    internal static void Include(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicMethods)] Type entityType)
    {
        var operation = $"{entityType.Name} media analysis";
        var plan = KoanCompositionScope.Declare(operation, static () => new MediaAnalysisPlan());
        if (plan._types.Contains(entityType)) return;

        if (MediaAnalysisMetadata.Resolve(entityType) is null)
            throw new InvalidOperationException(
                $"{entityType.Name} declares no [MediaAnalysis] or [Understand<T>]. The attribute carries the analysis " +
                "configuration; declare it on the Entity before including the Entity in a host's media-analysis plan.");

        DataAiModule.RegisterMediaAnalysisHooks(entityType);
        plan._types.Add(entityType);
    }
}
