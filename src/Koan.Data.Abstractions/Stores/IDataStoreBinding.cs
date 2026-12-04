using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>The source and already-issued unpartitioned container for one bound primitive store.</summary>
public interface IDataStoreBinding
{
    string Source { get; }
    ContainerName BaseContainer { get; }
}
