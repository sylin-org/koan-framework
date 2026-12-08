using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace Koan.Data.Vector.Model;

/// <summary>
/// The vector pillar's view of one Entity (ARCH-0152 M2b): the adapter it names through
/// <c>[VectorAdapter]</c>, folded from the descriptor's compiled declarations without Core knowing vector.
/// </summary>
public sealed class VectorFacet : IEntityFacet
{
    /// <summary>The vector adapter the type names; null when it names none.</summary>
    public string? Adapter { get; private set; }

    public void Compile(EntityDescriptor descriptor)
    {
        Adapter = descriptor.Declaration<IVectorAdapterAttribute>()?.Provider is { } provider &&
                  !string.IsNullOrWhiteSpace(provider)
            ? provider.Trim()
            : null;
    }
}
