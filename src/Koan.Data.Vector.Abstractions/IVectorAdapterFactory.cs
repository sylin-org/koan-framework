using Koan.Data.Abstractions;

namespace Koan.Data.Vector.Abstractions;

/// <summary>
/// Vector adapter marker: discovery, naming, and source routing come from <see cref="IAdapterFactory"/>
/// (ARCH-0103 §4.1). Adapters that can create stores implement <see cref="Stores.IVectorStoreFactory"/>; the
/// legacy repository-creation contract is closed (ARCH-0151 V16).
/// </summary>
public interface IVectorAdapterFactory : IAdapterFactory
{
}
