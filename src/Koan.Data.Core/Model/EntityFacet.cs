namespace Koan.Data.Core.Model;

/// <summary>
/// A pillar-owned view compiled from one Entity descriptor (ARCH-0152). A facet reads only the facts its pillar
/// owns and is requested through <see cref="EntityDescriptor.Facet{T}"/>, once per Entity type.
/// </summary>
public interface IEntityFacet
{
    /// <summary>Compiles this facet from its Entity's descriptor. Called once per Entity type.</summary>
    void Compile(EntityDescriptor descriptor);
}
