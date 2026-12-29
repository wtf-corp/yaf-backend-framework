using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace YAF.Testing.Integration;

/// <summary>
/// The TLS material of one <see cref="YafPostgreSqlFixture"/>: a CA and a server certificate it signs, generated when the fixture is
/// created and written as PEM files into a temporary directory of the fixture's own (specs/0038-m9-http-breadth/research.md §11). The
/// CA's key is never written. Disposing deletes the directory.
/// </summary>
internal sealed class PostgreSqlTls : IDisposable
{
    private readonly DirectoryInfo _directory;

    private PostgreSqlTls(DirectoryInfo directory) => _directory = directory;

    /// <summary>Gets the path of the server certificate, for the container.</summary>
    public string CertificatePath => Path.Combine(_directory.FullName, "server.crt");

    /// <summary>Gets the path of the server certificate's private key, for the container.</summary>
    public string KeyPath => Path.Combine(_directory.FullName, "server.key");

    /// <summary>Gets the path of the CA certificate, the only root a connection string of the fixture trusts.</summary>
    public string RootCertificatePath => Path.Combine(_directory.FullName, "ca.crt");

    /// <summary>Generates the certificates and writes them into a new temporary directory.</summary>
    /// <returns>The written material.</returns>
    public static PostgreSqlTls Create()
    {
        var now = TimeProvider.System.GetUtcNow();
        var (notBefore, notAfter) = (now.AddHours(-1), now.AddDays(2));

        using var caKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var caRequest = new CertificateRequest("CN=YAF test database CA", caKey, HashAlgorithmName.SHA256);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        caRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(caRequest.PublicKey, false));
        using var ca = caRequest.CreateSelfSigned(notBefore, notAfter);

        // The subject is no host name: only the alternative names decide which hosts VerifyFull accepts.
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        names.AddIpAddress(IPAddress.IPv6Loopback);
        using var serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=YAF test database", serverKey, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(ca, true, false));
        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7F;
        using var server = request.Create(ca, notBefore, notAfter, serial);

        var tls = new PostgreSqlTls(Directory.CreateTempSubdirectory("yaf-postgres-tls-"));
        File.WriteAllText(tls.CertificatePath, server.ExportCertificatePem());
        File.WriteAllText(tls.KeyPath, serverKey.ExportPkcs8PrivateKeyPem());
        File.WriteAllText(tls.RootCertificatePath, ca.ExportCertificatePem());
        return tls;
    }

    /// <summary>Returns whether the server certificate names <paramref name="host"/>, so that <c>SSL Mode=VerifyFull</c> accepts it.</summary>
    /// <param name="host">The host a connection string connects to.</param>
    /// <returns><see langword="true"/> for <c>localhost</c>, <c>127.0.0.1</c> and <c>::1</c>.</returns>
    public static bool Names(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
        || (IPAddress.TryParse(host, out var address) && (address.Equals(IPAddress.Loopback) || address.Equals(IPAddress.IPv6Loopback)));

    /// <summary>Deletes the directory and the files in it.</summary>
    public void Dispose() => _directory.Delete(recursive: true);
}
