using System.Diagnostics.CodeAnalysis;
using Koan.Data.Abstractions;
using Koan.Data.AI;

namespace Koan.Data.Core;

/// <summary>
/// Host-owned Data.AI declarations inside <c>AddKoan(koan =&gt; ...)</c>: <c>koan.Data.Embedding&lt;TEntity&gt;()</c>
/// and <c>koan.Data.MediaAnalysis&lt;TEntity&gt;()</c>.
/// </summary>
/// <remarks>
/// An Entity's <c>[Embedding]</c> or <c>[MediaAnalysis]</c>/<c>[Understand&lt;T&gt;]</c> attribute normally reaches a
/// host through its assembly's generated Entity discovery, with no declaration at all. These verbs are for an Entity
/// that discovery cannot see (an assembly compiled without Koan's generator, or a generic Entity closed at run time):
/// they include it in the host being composed, exactly as discovery would. The attribute still carries the
/// configuration; the verb only says this host composes the Entity. A verb is idempotent per host and is accepted only
/// while the host composes.
/// </remarks>
public static class DataAiCompositionExtensions
{
    extension(DataCompositionBuilder data)
    {
        /// <summary>
        /// Includes <typeparamref name="TEntity"/>'s <c>[Embedding]</c> declaration in this host: its embed-on-save
        /// hook, its derived vector space and, for <c>Async = true</c>, its background work.
        /// </summary>
        [RequiresUnreferencedCode("Embedding hooks close generic registrations over the Entity type.")]
        [RequiresDynamicCode("Embedding hooks close generic registrations over the Entity type.")]
        public DataCompositionBuilder Embedding<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicMethods)] TEntity>()
            where TEntity : class, IEntity<string>
        {
            EmbeddingPlan.Include(typeof(TEntity));
            return data;
        }

        /// <summary>
        /// Includes <typeparamref name="TEntity"/>'s <c>[MediaAnalysis]</c> or <c>[Understand&lt;T&gt;]</c> declaration in
        /// this host: its analyse-on-save hooks and, for <c>Async = true</c>, its background work.
        /// </summary>
        [RequiresUnreferencedCode("Media analysis hooks close generic registrations over the Entity type.")]
        [RequiresDynamicCode("Media analysis hooks close generic registrations over the Entity type.")]
        public DataCompositionBuilder MediaAnalysis<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicMethods)] TEntity>()
            where TEntity : class, IEntity<string>
        {
            MediaAnalysisPlan.Include(typeof(TEntity));
            return data;
        }
    }
}
