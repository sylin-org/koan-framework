namespace Koan.Data.Abstractions.Sources;

/// <summary>
/// The capability of the stable default data node, so a node elsewhere can depend on the current default
/// without naming its physical source (<c>NodeDependency.OnCapability&lt;IDataDefaultSource&gt;()</c>). The data module declares
/// that node when the host starts and rebinds it at cutover. A host that elects no default has no such node.
/// </summary>
public interface IDataDefaultSource;
