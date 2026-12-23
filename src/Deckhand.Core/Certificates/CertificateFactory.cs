using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Deckhand.Core.Certificates;

/// <summary>
/// Creates the agent's self-signed HTTPS certificate.
/// </summary>
public static class CertificateFactory
{
    public const string SubjectName = "CN=Deckhand Agent";

    /// <summary>
    /// Long validity: clients pin the fingerprint, so the certificate must survive IP changes.
    /// </summary>
    public const int ValidityYears = 10;

    private const string ServerAuthenticationOid = "1.3.6.1.5.5.7.3.1";
    private static readonly TimeSpan Backdate = TimeSpan.FromMinutes(5);

    public static X509Certificate2 Create(
        IEnumerable<string> dnsNames,
        IEnumerable<IPAddress> ipAddresses,
        DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(dnsNames);
        ArgumentNullException.ThrowIfNull(ipAddresses);

        var dnsList = dnsNames
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var ipList = ipAddresses.Distinct().ToList();

        // Keep the certificate useful for ordinary hostname/IP validation too, even though
        // Deckhand clients trust it by pinned fingerprint.
        if (dnsList.Count == 0)
        {
            dnsList.Add("localhost");
        }

        if (ipList.Count == 0)
        {
            ipList.Add(IPAddress.Loopback);
        }

        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            SubjectName,
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(
            certificateAuthority: false,
            hasPathLengthConstraint: false,
            pathLengthConstraint: 0,
            critical: true));

        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
            critical: true));

        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new(ServerAuthenticationOid) },
            critical: false));

        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));

        var sanBuilder = new SubjectAlternativeNameBuilder();
        foreach (var dnsName in dnsList)
        {
            sanBuilder.AddDnsName(dnsName);
        }

        foreach (var ipAddress in ipList)
        {
            sanBuilder.AddIpAddress(ipAddress);
        }

        request.CertificateExtensions.Add(sanBuilder.Build());

        var notBefore = new DateTimeOffset(nowUtc.UtcDateTime - Backdate);
        var notAfter = notBefore.AddYears(ValidityYears);

        using var created = request.CreateSelfSigned(notBefore, notAfter);

        // Windows TLS requires the private key to live in a key container rather than be ephemeral.
        var password = Guid.NewGuid().ToString("N");
        var pfx = created.Export(X509ContentType.Pfx, password);
        return X509CertificateLoader.LoadPkcs12(
            pfx,
            password,
            X509KeyStorageFlags.UserKeySet,
            Pkcs12LoaderLimits.Defaults);
    }
}
