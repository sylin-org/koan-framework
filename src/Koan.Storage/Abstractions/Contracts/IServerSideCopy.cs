namespace Koan.Storage.Abstractions;

/// <summary>A store that copies an object without the bytes leaving it.</summary>
public interface IServerSideCopy
{
    /// <summary>Copies the source object to the target; false when the store declined and the layer should stream.</summary>
    Task<bool> Copy(ContainerName sourceContainer, ObjectKey sourceKey, ContainerName targetContainer, ObjectKey targetKey, CancellationToken ct = default);
}
