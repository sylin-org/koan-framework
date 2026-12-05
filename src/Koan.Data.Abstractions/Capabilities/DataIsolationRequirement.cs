namespace Koan.Data.Abstractions.Capabilities;

/// <summary>Declares the isolation guarantee a managed field or read filter requires from a store binding.</summary>
public enum DataIsolationRequirement
{
    None = 0,
    RowScoped = 1,
    ContainerScoped = 2,
    DatabaseScoped = 3
}
