using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Deckhand.Core.Certificates;
using Deckhand.Core.Configuration;

namespace Deckhand.Tests;

public sealed class CertificateTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly ManualTimeProvider _time = new();
    private readonly string _settingsPath;

    public CertificateTests()
    {
        _settingsPath = Path.Combine(_temp.Path, "settings.json");
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Factory_CreatesSelfSignedServerCertificate_WithLongValidityAndSans()
    {
        var now = _time.GetUtcNow();
        using var certificate = CertificateFactory.Create(
            ["deckhand-pc", "localhost"],
            [IPAddress.Parse("192.168.1.50"), IPAddress.Loopback],
            now);

        Assert.True(certificate.HasPrivateKey);
        Assert.Equal("CN=Deckhand Agent", certificate.Subject);
        Assert.Equal("CN=Deckhand Agent", certificate.Issuer);
        Assert.Equal(now.UtcDateTime.AddMinutes(-5), certificate.NotBefore.ToUniversalTime());
        Assert.Equal(now.UtcDateTime.AddMinutes(-5).AddYears(10), certificate.NotAfter.ToUniversalTime());
        Assert.True(certificate.NotAfter.ToUniversalTime() > now.UtcDateTime.AddYears(9));

        var enhancedKeyUsage = Assert.Single(certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>());
        Assert.Contains(
            enhancedKeyUsage.EnhancedKeyUsages.Cast<Oid>(),
            oid => oid.Value == "1.3.6.1.5.5.7.3.1");

        var subjectAlternativeNames = Assert.Single(
            certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>());
        Assert.Contains("deckhand-pc", subjectAlternativeNames.EnumerateDnsNames());
        Assert.Contains("localhost", subjectAlternativeNames.EnumerateDnsNames());
        Assert.Contains(IPAddress.Parse("192.168.1.50"), subjectAlternativeNames.EnumerateIPAddresses());
        Assert.Contains(IPAddress.Loopback, subjectAlternativeNames.EnumerateIPAddresses());
    }

    [Fact]
    public void Fingerprint_IsSha256_AndFormatsForDisplayAndComparison()
    {
        using var certificate = CertificateFactory.Create(["localhost"], [IPAddress.Loopback], _time.GetUtcNow());

        var hex = Fingerprint.ComputeSha256Hex(certificate);

        Assert.Equal(64, hex.Length);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(certificate.RawData)), hex);
        Assert.Equal(hex.ToUpperInvariant(), hex);

        var colon = Fingerprint.FormatColon(hex);
        Assert.Equal(95, colon.Length);
        Assert.Equal(hex, colon.Replace(":", string.Empty));

        var multiline = Fingerprint.FormatMultiline(hex, bytesPerLine: 16);
        var lines = multiline.Split(Environment.NewLine);
        Assert.Equal(2, lines.Length);
        Assert.All(lines, line => Assert.Equal(16 * 3 - 1, line.Length));
        Assert.Equal(hex, string.Concat(lines).Replace(":", string.Empty));
    }

    [Fact]
    public void Service_CreatesCertificateOnce_AndReusesItWhenIpAddressesChange()
    {
        var settingsStore = new AgentSettingsStore(_settingsPath);
        settingsStore.LoadOrCreate();
        var store = new InMemoryCertificateStore();
        var identity = new CertificateIdentity(
            ["deckhand-pc", "localhost"],
            [IPAddress.Parse("192.168.1.10"), IPAddress.Loopback]);
        var identityCalls = 0;
        var service = new CertificateService(store, settingsStore, _time, () =>
        {
            identityCalls++;
            return identity;
        });

        var first = service.GetOrCreate();
        try
        {
            Assert.Equal(1, identityCalls);
            Assert.Equal(1, store.AddCount);
            Assert.Equal(first.Thumbprint, settingsStore.Load().CertificateThumbprint);

            // The PC gets a new LAN address: the existing certificate must still be returned.
            identity = new CertificateIdentity(
                ["deckhand-pc", "localhost"],
                [IPAddress.Parse("192.168.1.99"), IPAddress.Loopback]);

            var second = service.GetOrCreate();

            Assert.Same(first, second);
            Assert.Equal(1, identityCalls);
            Assert.Equal(1, store.AddCount);
            Assert.Empty(store.Removed);
            Assert.Equal(first.Thumbprint, settingsStore.Load().CertificateThumbprint);
        }
        finally
        {
            first.Dispose();
        }
    }

    [Fact]
    public void Service_ReplacesExpiredCertificate()
    {
        var settingsStore = new AgentSettingsStore(_settingsPath);
        settingsStore.LoadOrCreate();
        var store = new InMemoryCertificateStore();

        using var expired = CertificateFactory.Create(
            ["deckhand-pc"],
            [IPAddress.Loopback],
            _time.GetUtcNow().AddYears(-11));
        store.Add(expired);
        settingsStore.Save(new AgentSettings
        {
            Port = 47470,
            CertificateThumbprint = expired.Thumbprint,
        });
        Assert.Equal(1, store.AddCount);

        var service = new CertificateService(
            store,
            settingsStore,
            _time,
            () => new CertificateIdentity(["deckhand-pc", "localhost"], [IPAddress.Loopback, IPAddress.Parse("192.168.1.10")]));

        var replacement = service.GetOrCreate();
        try
        {
            Assert.NotEqual(expired.Thumbprint, replacement.Thumbprint);
            Assert.Equal(2, store.AddCount);
            Assert.Contains(expired.Thumbprint, store.Removed);
            Assert.Equal(replacement.Thumbprint, settingsStore.Load().CertificateThumbprint);
            Assert.True(replacement.NotAfter.ToUniversalTime() > _time.GetUtcNow().UtcDateTime.AddYears(9));
        }
        finally
        {
            replacement.Dispose();
        }
    }

    [Fact]
    public void SettingsStore_CreatesDefaultPort_AndRoundTripsChanges()
    {
        var store = new AgentSettingsStore(_settingsPath);
        Assert.False(File.Exists(_settingsPath));

        var defaults = store.LoadOrCreate();

        Assert.Equal(47470, defaults.Port);
        Assert.Null(defaults.CertificateThumbprint);
        Assert.True(File.Exists(_settingsPath));
        Assert.Contains("47470", File.ReadAllText(_settingsPath));

        store.Save(defaults with { Port = 48000, CertificateThumbprint = "ABC123" });

        var loaded = store.Load();
        Assert.Equal(48000, loaded.Port);
        Assert.Equal("ABC123", loaded.CertificateThumbprint);
        Assert.Contains("48000", File.ReadAllText(_settingsPath));
        Assert.Empty(Directory.GetFiles(_temp.Path, "*.tmp"));
    }

    [Fact]
    public void SettingsStore_RejectsInvalidSettings()
    {
        var store = new AgentSettingsStore(_settingsPath);
        Assert.Throws<InvalidDataException>(() => store.Save(new AgentSettings { Port = 0 }));
        Assert.Throws<InvalidDataException>(() => store.Save(new AgentSettings { Port = 70000 }));

        File.WriteAllText(_settingsPath, "{ not json");
        Assert.Throws<InvalidDataException>(() => store.Load());

        File.WriteAllText(_settingsPath, """{"port":0}""");
        Assert.Throws<InvalidDataException>(() => store.Load());
    }
}
