using Koan.Core.Http;

namespace Koan.Aws.Shared;

/// <summary>
/// A socket handler for an AWS SDK client that trusts the system roots, plus the PEM roots at a path (the AWS Emulator's
/// per-run <c>ca.pem</c>, a private endpoint's CA), through core's <see cref="RootTrust"/>. It goes when DynamoDb takes
/// <see cref="HttpProfile.TrustedRoots"/> through its profile (key-value card KV3a).
/// </summary>
internal static class AwsPrivateTrust
{
    public static SocketsHttpHandler CreateHandler(string? caCertificatePath) => new()
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        SslOptions = { RemoteCertificateValidationCallback = string.IsNullOrWhiteSpace(caCertificatePath) ? null : RootTrust.Validation(caCertificatePath) }
    };
}
