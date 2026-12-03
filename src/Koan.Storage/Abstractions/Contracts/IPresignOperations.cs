namespace Koan.Storage.Abstractions;

/// <summary>A store that mints presigned URLs; a native operation nothing else can stand in for.</summary>
public interface IPresignOperations
{
    /// <summary>The shortest expiry the store signs.</summary>
    TimeSpan MinExpiry { get; }

    /// <summary>The longest expiry the store signs.</summary>
    TimeSpan MaxExpiry { get; }

    Task<Uri> PresignRead(ContainerName container, ObjectKey key, TimeSpan expiry, CancellationToken ct = default);
    Task<Uri> PresignWrite(ContainerName container, ObjectKey key, TimeSpan expiry, string? contentType = null, CancellationToken ct = default);
}
