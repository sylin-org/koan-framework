using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace Koan.Storage.Connector.S3.Tests.Conformance;

/// <summary>
/// The test side's own HTTP handler for calling a presigned URL on a private-CA HTTPS endpoint (the AWS Emulator's
/// per-run <c>ca.pem</c>, or the oracle's). It is built here rather than borrowed from the connector, whose
/// <c>AwsPrivateTrust</c> is internal and is itself under test: system trust first, then only an untrusted chain
/// that builds to the PEM root is forgiven. A name mismatch stays a failure and validation is never disabled.
/// </summary>
public static class PrivateRootTrust
{
    public static HttpMessageHandler CreateHandler(string? caCertificatePath)
    {
        var handler = new SocketsHttpHandler();
        if (string.IsNullOrWhiteSpace(caCertificatePath)) return handler;

        handler.SslOptions = new SslClientAuthenticationOptions
        {
            RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                errors == SslPolicyErrors.None
                || (errors == SslPolicyErrors.RemoteCertificateChainErrors && ChainsTo(certificate, caCertificatePath))
        };
        return handler;
    }

    private static bool ChainsTo(X509Certificate? certificate, string caCertificatePath)
    {
        if (certificate is null) return false;
        var roots = new X509Certificate2Collection();
        roots.ImportFromPemFile(caCertificatePath);
        try
        {
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.CustomTrustStore.AddRange(roots);
            using var leaf = new X509Certificate2(certificate);
            return chain.Build(leaf);
        }
        finally
        {
            foreach (var root in roots) root.Dispose();
        }
    }
}
