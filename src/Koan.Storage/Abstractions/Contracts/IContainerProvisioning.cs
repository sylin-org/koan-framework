namespace Koan.Storage.Abstractions;

/// <summary>
/// A store whose containers exist apart from the objects in them, so one can be missing (an S3 bucket). The layer runs
/// provisioning step P1 through it once per container, on first write: it asks whether the container exists, and
/// creates it only when core's <c>ProvisioningGate</c> allows (ARCH-0151, storage layer 7). A store whose containers
/// come into being with their first object (a directory under the application's own route) does not implement it.
/// </summary>
public interface IContainerProvisioning
{
    /// <summary>The setting that gives this store its consent to create containers in Production.</summary>
    string ConsentSetting { get; }

    /// <summary>Whether that consent is given.</summary>
    bool Consent { get; }

    /// <summary>Whether <paramref name="container"/> exists.</summary>
    Task<bool> ContainerExists(ContainerName container, CancellationToken ct = default);

    /// <summary>Creates <paramref name="container"/>; a container another host created first counts as created.</summary>
    Task CreateContainer(ContainerName container, CancellationToken ct = default);
}
