using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;

namespace Kemra.Api.Tests;

/// <summary>
/// Ephemeral self-signed HTTPS certificate for local Kestrel smoke tests. It is held in memory,
/// never added to a Windows certificate store, and is accepted only by the test HTTP clients.
/// </summary>
internal sealed class TestHttpsCertificate : IDisposable
{
    private readonly RSA? _key;

    private TestHttpsCertificate(RSA? key, X509Certificate2 certificate)
    {
        _key = key;
        Certificate = certificate;
    }

    public X509Certificate2 Certificate { get; }

    public static TestHttpsCertificate Create()
    {
        // On Windows, prefer the user's existing localhost dev certificate when present.
        // The isolated Codex profile does not share the dell profile's certificate store.
        using (var store = new X509Store(StoreName.My, StoreLocation.CurrentUser))
        {
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            var localDevelopmentCertificate = store.Certificates
                .OfType<X509Certificate2>()
                .FirstOrDefault(certificate =>
                    certificate.HasPrivateKey
                    && certificate.NotBefore <= DateTime.UtcNow
                    && certificate.NotAfter > DateTime.UtcNow
                    && certificate.Subject.Contains("CN=localhost", StringComparison.OrdinalIgnoreCase));

            if (localDevelopmentCertificate is not null)
                return new TestHttpsCertificate(null, new X509Certificate2(localDevelopmentCertificate));
        }

        var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var subjectAlternativeNames = new SubjectAlternativeNameBuilder();
        subjectAlternativeNames.AddDnsName("localhost");
        subjectAlternativeNames.AddIpAddress(IPAddress.Loopback);
        subjectAlternativeNames.AddIpAddress(IPAddress.IPv6Loopback);
        request.CertificateExtensions.Add(subjectAlternativeNames.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));

        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.1")], false));

        using var publicCertificate = request.Create(
            request.SubjectName,
            X509SignatureGenerator.CreateForRSA(key, RSASignaturePadding.Pkcs1),
            DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddDays(1),
            RandomNumberGenerator.GetBytes(16));
        var certificate = publicCertificate.CopyWithPrivateKey(key);
        return new TestHttpsCertificate(key, certificate);
    }

    public static void ConfigureKestrel(IWebHostBuilder webHost, TestHttpsCertificate certificate) =>
        webHost.ConfigureKestrel(options =>
            options.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate.Certificate)));

    public void Dispose()
    {
        Certificate.Dispose();
        _key?.Dispose();
    }
}
