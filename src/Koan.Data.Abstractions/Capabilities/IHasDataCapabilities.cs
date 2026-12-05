namespace Koan.Data.Abstractions.Capabilities;

/// <summary>Exposes typed data capabilities bound once for a store path or facade.</summary>
public interface IHasDataCapabilities
{
    DataCapabilities Capabilities { get; }
}
