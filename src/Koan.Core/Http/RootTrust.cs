using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Koan.Core.Http;

/// <summary>
/// The one way Koan trusts a private certificate authority (ARCH-0151, core layer 5.5): the roots in a PEM file, such
/// as an emulator's per-run <c>ca.pem</c> or a private endpoint's CA. System trust is tried first and stays
/// authoritative; only a chain that system trust rejects is looked at again, and only that error is forgiven, when the
/// chain builds to a root in the file. A name mismatch or a missing certificate stays a failure. Validation is never
/// turned off.
/// </summary>
/// <remarks><see cref="HttpProfile.TrustedRoots"/> applies it to every <see cref="AdapterHttp"/> socket; an SDK that
/// builds its own socket handler takes <see cref="Validation"/>.</remarks>
public static class RootTrust
{
    /// <summary>
    /// A certificate check that accepts what system trust accepts, and a chain it rejects only when that chain builds to
    /// a root in <paramref name="pemPath"/>. The file is read on each such repair, never cached, so a CA that is issued
    /// again under the same path (an emulator restarted) is honoured by the next handshake.
    /// </summary>
    /// <param name="pemPath">The PEM file of trusted roots. A file that is missing, unreadable or empty trusts nothing
    /// more than the system does.</param>
    public static RemoteCertificateValidationCallback Validation(string pemPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pemPath);
        return (_, certificate, sslChain, errors) =>
            errors == SslPolicyErrors.None
            || (errors == SslPolicyErrors.RemoteCertificateChainErrors && ChainsTo(certificate, sslChain, pemPath));
    }

    private static bool ChainsTo(X509Certificate? certificate, X509Chain? sslChain, string pemPath)
    {
        if (certificate is null) return false;

        X509Certificate2Collection roots = [];
        try
        {
            roots.ImportFromPemFile(pemPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
        {
            return false;
        }

        try
        {
            if (roots.Count == 0) return false;
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            chain.ChainPolicy.CustomTrustStore.AddRange(roots);
            if (sslChain is not null)
            {
                for (var i = 1; i < sslChain.ChainElements.Count; i++)
                    chain.ChainPolicy.ExtraStore.Add(sslChain.ChainElements[i].Certificate);
            }
            using var leaf = new X509Certificate2(certificate);
            // It widens who may have signed the certificate, never whom it names.
            return chain.Build(leaf);
        }
        finally
        {
            foreach (var root in roots) root.Dispose();
        }
    }
}
