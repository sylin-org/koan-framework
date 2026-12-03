using Koan.Data.Core.Model;

namespace Koan.Data.Core.Lifecycle;

/// <summary>
/// Framework or module contributor that attaches lifecycle handlers to matching entity types
/// when their repository pipeline is constructed.
/// </summary>
public interface IEntityLifecycleContributor
{
    /// <summary>Returns true when this contributor should configure <paramref name="entity"/>. Contributors are
    /// independent: none relies on another configuring the same Entity first.</summary>
    bool AppliesTo(EntityDescriptor entity);

    /// <summary>Configures lifecycle handlers on <paramref name="lifecycle"/> for <typeparamref name="TEntity"/>.</summary>
    void Configure<TEntity>(EntityLifecycleBuilder<TEntity> lifecycle) where TEntity : class;
}
