using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace Koan.Aws.Shared;

/// <summary>
/// Builds an HTTP handler that additionally trusts the roots in one PEM file (the AWS Emulator's
/// per-run <c>ca.pem</c>, or a private S3-compatible endpoint's CA). System trust is tried first and
/// stays authoritative for every other server; validation is never disabled.
/// </summary>
internal static class AwsPrivateTrust
{
    /// <summary>
    /// A handler that trusts the system roots, plus the PEM roots at <paramref name="caCertificatePath"/>
    /// when one is given. The file is re-read per handshake only on a system-trust failure, because the
    /// emulator issues a new certificate on every start and a path stays valid across restarts.
    /// </summary>
    public static SocketsHttpHandler CreateHandler(string? caCertificatePath)
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };

        if (string.IsNullOrWhiteSpace(caCertificatePath)) return handler;

        handler.SslOptions = new SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                errors == SslPolicyErrors.None
                // Only an untrusted chain is repairable by a private root; a name mismatch or a missing
                // certificate stays a failure.
                || (errors == SslPolicyErrors.RemoteCertificateChainErrors
                    && ChainsToPrivateRoot(certificate, caCertificatePath))
        };
        return handler;
    }

    internal static bool ChainsToPrivateRoot(X509Certificate? certificate, string caCertificatePath)
    {
        if (certificate is null) return false;

        X509Certificate2Collection roots;
        try
        {
            roots = [];
            roots.ImportFromPemFile(caCertificatePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            return false;
        }

        if (roots.Count == 0) return false;

        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.CustomTrustStore.AddRange(roots);

        using var leaf = new X509Certificate2(certificate);
        try
        {
            // Name mismatch is deliberately not forgiven: this only widens *who signed it*.
            return chain.Build(leaf);
        }
        finally
        {
            foreach (var root in roots) root.Dispose();
        }
    }
}
