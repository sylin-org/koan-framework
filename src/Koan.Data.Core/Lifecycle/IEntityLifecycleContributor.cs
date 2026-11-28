namespace Koan.Data.Core.Lifecycle;

/// <summary>
/// Framework or module contributor that attaches lifecycle handlers to matching entity types
/// when their repository pipeline is constructed.
/// </summary>
public interface IEntityLifecycleContributor
{
    /// <summary>Returns true when this contributor should configure <paramref name="entityType"/>.</summary>
    bool AppliesTo(Type entityType);

    /// <summary>Configures lifecycle handlers on <paramref name="lifecycle"/> for <typeparamref name="TEntity"/>.</summary>
    void Configure<TEntity>(EntityLifecycleBuilder<TEntity> lifecycle) where TEntity : class;
}
