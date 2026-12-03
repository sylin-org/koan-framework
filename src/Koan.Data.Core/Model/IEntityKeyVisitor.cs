using System.ComponentModel;
using Koan.Data.Abstractions;

namespace Koan.Data.Core.Model;

/// <summary>
/// Receives an Entity's <c>(TEntity, TKey)</c> as static type arguments from <see cref="EntityOperations.Accept{TResult}"/>.
/// </summary>
/// <remarks>
/// <para>This is the NativeAOT-safe way for a pillar that holds an Entity only as a <see cref="Type"/> to reach key-typed
/// code: implement <see cref="Visit{TEntity, TKey}"/> with the work a <c>MakeGenericMethod(entityType, keyType)</c> call or a
/// <c>MakeGenericType(definition, entityType, keyType)</c> would have done, carrying its arguments as fields of the visitor.
/// The instantiation is reached from the Entity's generated operations, so it exists for a value-type key (ARCH-0150).</para>
/// <code>
/// sealed class RepositoryProbe : IEntityKeyVisitor&lt;bool&gt;
/// {
///     public bool Visit&lt;TEntity, TKey&gt;() where TEntity : class, IEntity&lt;TKey&gt; where TKey : notnull
///         =&gt; typeof(TKey).IsValueType;
/// }
/// var valueKeyed = EntityOperations.For(entityType).Accept(new RepositoryProbe());
/// </code>
/// </remarks>
/// <typeparam name="TResult">What the visit returns.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IEntityKeyVisitor<out TResult>
{
    /// <summary>Runs with the visited Entity's type and key type.</summary>
    TResult Visit<TEntity, TKey>()
        where TEntity : class, IEntity<TKey>
        where TKey : notnull;
}
