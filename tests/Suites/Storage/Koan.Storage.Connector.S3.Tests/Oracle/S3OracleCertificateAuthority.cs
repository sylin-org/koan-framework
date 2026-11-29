using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Koan.Storage.Connector.S3.Tests.Oracle;

/// <summary>
/// A throwaway private certificate authority, issued in-process: a self-signed root and one TLS server
/// certificate for <c>127.0.0.1</c>/<c>localhost</c> signed by it. This mirrors the AWS Emulator, which issues a
/// fresh CA on every start and writes it to <c>ca.pem</c>; it is the only hermetic way to prove that
/// <c>CaCertificatePath</c> widens trust to exactly that root.
/// </summary>
public sealed class S3OracleCertificateAuthority : IDisposable
{
    private const string ServerAuthOid = "1.3.6.1.5.5.7.3.1";
    private const int KeySize = 2048;

    private S3OracleCertificateAuthority(X509Certificate2 root, X509Certificate2 server)
    {
        Root = root;
        ServerCertificate = server;
    }

    /// <summary>The root (public part only is exported to PEM).</summary>
    public X509Certificate2 Root { get; }

    /// <summary>The TLS server certificate, with its private key, signed by <see cref="Root"/>.</summary>
    public X509Certificate2 ServerCertificate { get; }

    public static S3OracleCertificateAuthority Create(string commonName)
    {
        var now = DateTimeOffset.UtcNow;
        using var rootKey = RSA.Create(KeySize);
        var rootRequest = new CertificateRequest($"CN={commonName} Root", rootKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        rootRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        rootRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(rootRequest.PublicKey, false));
        var root = rootRequest.CreateSelfSigned(now.AddMinutes(-10), now.AddDays(2));

        using var serverKey = RSA.Create(KeySize);
        var serverRequest = new CertificateRequest("CN=127.0.0.1", serverKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        serverRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        serverRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        serverRequest.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(ServerAuthOid)], false));
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        names.AddDnsName("localhost");
        serverRequest.CertificateExtensions.Add(names.Build());
        serverRequest.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(root, true, false));

        using var issued = serverRequest.Create(root, now.AddMinutes(-5), now.AddDays(1), RandomNumberGenerator.GetBytes(16));
        using var withKey = issued.CopyWithPrivateKey(serverKey);

        // SChannel cannot serve a certificate whose key is ephemeral; a PKCS#12 round-trip gives it a usable key.
        var server = X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null);
        return new S3OracleCertificateAuthority(root, server);
    }

    /// <summary>Writes the root, PEM-encoded, to <paramref name="path"/> (the shape of the emulator's <c>ca.pem</c>).</summary>
    public void WriteRootPem(string path) => File.WriteAllText(path, Root.ExportCertificatePem());

    public void Dispose()
    {
        ServerCertificate.Dispose();
        Root.Dispose();
    }
}
