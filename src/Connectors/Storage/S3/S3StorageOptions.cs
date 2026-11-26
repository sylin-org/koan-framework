namespace Koan.Storage.Connector.S3;

/// <summary>
/// Configuration for S3-compatible storage.
/// </summary>
public sealed class S3StorageOptions
{
    /// <summary>
    /// S3 endpoint URL (e.g., "https://s3.example.com").
    /// </summary>
    public string? Endpoint { get; set; }

    /// <summary>
    /// Access key for S3 authentication.
    /// </summary>
    public string? AccessKey { get; set; }

    /// <summary>
    /// Secret key for S3 authentication.
    /// </summary>
    public string? SecretKey { get; set; }

    /// <summary>
    /// Prefix for bucket names, derived from AppIdentity.Code.
    /// Example: "snap-vault" → bucket "snap-vault-photos".
    /// </summary>
    public string? BucketPrefix { get; set; }

    /// <summary>
    /// Use HTTPS for S3 connections. Default: false.
    /// </summary>
    public bool UseSsl { get; set; }

    /// <summary>
    /// AWS region for S3 endpoints. Default: "us-east-1".
    /// </summary>
    public string Region { get; set; } = "us-east-1";

    /// <summary>
    /// Optional presigning HTTP endpoint (e.g., "http://localhost:7185").
    /// Required for <see cref="Koan.Storage.Abstractions.IPresignOperations"/>.
    /// </summary>
    public string? MossEndpoint { get; set; }

    /// <summary>
    /// Optional storage replica set name.
    /// </summary>
    public string? ReplicaSet { get; set; }
}
