using Koan.Core.Nodes;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;

namespace Koan.Data.Abstractions.Stores;

/// <summary>The source, physical source node, plan, and already-issued unpartitioned container for one bound primitive store.</summary>
public interface IDataStoreBinding
{
    string Source { get; }
    ContainerName BaseContainer { get; }
    AdapterNode SourceNode { get; }
    DataSourcePlan Plan { get; }
}
