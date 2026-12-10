using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace Koan.Testing;

/// <summary>
/// The kit's own Entity for the hostile-value specs of <see cref="EntityConformanceSpecs{TEntity, TKey}"/>: one string
/// member that carries a value an adapter must preserve and match exactly. It is separate from the consumer's entity so
/// every adapter the kit runs against meets the same corpus.
/// </summary>
[FrameworkEntity]
public sealed class HostileValueEntity : Entity
{
    public string Text { get; set; } = string.Empty;
}
