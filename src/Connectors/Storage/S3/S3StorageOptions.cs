namespace Koan.Storage.Connector.S3;

/// <summary>
/// Configuration for S3-compatible storage.
/// </summary>
public sealed class S3StorageOptions
{
    /// <summary>
    /// S3 endpoint. Accepts an absolute URL (<c>https://s3.example.com</c>, whose scheme then decides
    /// TLS) or a bare <c>host:port</c> combined with <see cref="UseSsl"/>.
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
    /// Use HTTPS for S3 connections when <see cref="Endpoint"/> carries no scheme. Default: false.
    /// </summary>
    public bool UseSsl { get; set; }

    /// <summary>
    /// AWS region for S3 endpoints. Default: "us-east-1".
    /// </summary>
    public string Region { get; set; } = "us-east-1";

    /// <summary>
    /// Optional Zen Garden (Moss) presigning endpoint (e.g., "http://localhost:7185"). When set, presigned
    /// URLs are requested from it; when absent they are signed locally with Signature Version 4.
    /// </summary>
    public string? MossEndpoint { get; set; }

    /// <summary>
    /// Path to a PEM file whose certificates are trusted in addition to the system roots, for an HTTPS
    /// endpoint signed by a private authority (the AWS Emulator's per-run <c>ca.pem</c>, an on-premises
    /// S3-compatible store). Certificate validation is never disabled.
    /// </summary>
    public string? CaCertificatePath { get; set; }

    /// <summary>
    /// This store's consent to create a missing bucket in Production. Outside Production a missing bucket is created on
    /// its first write; in Production only with this consent or <c>Koan:AllowMagicInProduction</c> (core's provisioning
    /// gate). Default: false, because on a real account the bucket is provisioned infrastructure.
    /// </summary>
    public bool AllowProductionProvisioning { get; set; }

    /// <summary>
    /// Adopt a locally running AWS Emulator (<c>~/.aws/emulator/&lt;port&gt;/</c>) when no
    /// <see cref="Endpoint"/> is configured and no <c>AWS_*</c> identity or endpoint variable is set.
    /// Default: true; refused in Production unless Koan's magic-in-production consent is given.
    /// </summary>
    public bool DiscoverEmulator { get; set; } = true;

    /// <summary>
    /// The casing of object keys. Default <see cref="Koan.Storage.Abstractions.StorageNameCasing.Lower"/>: keys are
    /// case-insensitive, as on every store. <see cref="Koan.Storage.Abstractions.StorageNameCasing.AsGiven"/> keeps
    /// them as given, for a bucket that already holds mixed-case objects Koan did not write. Read once.
    /// </summary>
    public Koan.Storage.Abstractions.StorageNameCasing KeyCasing { get; set; } = Koan.Storage.Abstractions.StorageNameCasing.Lower;
}
