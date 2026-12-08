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
    AdapterNode BindingNode { get; }
    AdapterNode VariantNode(ContainerName container);
    /// <summary>Family-typed state slot attached to this binding without declaring or activating its source node.</summary>
    object Slot(Type type, Func<object> create);

    /// <summary>Typed convenience over <see cref="Slot(Type, Func{object})"/>.</summary>
    T Slot<T>(Func<T> create) where T : class => (T)Slot(typeof(T), () => create());
    DataSourcePlan Plan { get; }
}

/// <summary>One resolved storage variant: the issued container and its variant node once attached.</summary>
public readonly record struct StorageLocation(ContainerName Container, AdapterNode? Node);
