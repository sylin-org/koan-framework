namespace Koan.Data.Abstractions.Sources;

/// <summary>
/// The capability the node of the data source a host elected as its default carries, so a node elsewhere can depend on
/// it without naming the source (<c>NodeDependency.OnCapability&lt;IDataDefaultSource&gt;()</c>). The data module declares
/// that node when the host starts; a host that elects no default has no such node.
/// </summary>
public interface IDataDefaultSource;
