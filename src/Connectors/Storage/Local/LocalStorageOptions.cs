using System.ComponentModel.DataAnnotations;
using Koan.Storage.Connector.Local.Infrastructure;

namespace Koan.Storage.Connector.Local;

public sealed class LocalStorageOptions
{
    /// <summary>
    /// Directory that holds stored bytes, relative to the content root unless rooted. Defaults to
    /// <see cref="LocalStorageConstants.DefaultBasePath"/> so a bare reference composes. Explicitly
    /// configuring an empty path still fails validation, because that states an intent the connector
    /// cannot honor.
    /// </summary>
    [Required]
    public string BasePath { get; set; } = LocalStorageConstants.DefaultBasePath;

    /// <summary>How often the store reconciles its records with its blobs, on the host's clock. The sweep also runs
    /// once when the store's node comes up.</summary>
    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>How long a blob no instance names, a stale count, or a leftover temporary file is left alone before the
    /// sweep acts on it, so a write in flight is never mistaken for debris.</summary>
    public TimeSpan SweepGrace { get; set; } = TimeSpan.FromMinutes(10);
}
