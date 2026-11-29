namespace Koan.Storage.Connector.S3.Tests.Oracle;

/// <summary>How an <see cref="S3WireOracle"/> is started.</summary>
public sealed class S3WireOracleOptions
{
    /// <summary>The region the oracle signs for; requests scoped to any other region are refused.</summary>
    public string Region { get; init; } = "us-east-1";

    /// <summary>Serve HTTPS with a certificate issued by a fresh private CA (see <see cref="S3WireOracle.CaCertificatePath"/>).</summary>
    public bool Https { get; init; }

    /// <summary>
    /// The most keys one ListObjectsV2 page may carry, whatever <c>max-keys</c> asks for. Amazon S3 caps a page at
    /// 1000; a small value forces a client to follow continuation tokens.
    /// </summary>
    public int MaxKeysPerPage { get; init; } = 1000;
}
