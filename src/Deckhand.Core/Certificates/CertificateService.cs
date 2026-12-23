using System.Net;
using System.Security.Cryptography.X509Certificates;

namespace Deckhand.Core.Certificates;

public sealed record CertificateIdentity(IReadOnlyList<string> DnsNames, IReadOnlyList<IPAddress> IpAddresses);

/// <summary>
/// Abstraction over the certificate store so certificate lifecycle logic can be tested.
/// </summary>
public interface ICertificateStore
{
    X509Certificate2? FindByThumbprint(string thumbprint);

    /// <summary>
    /// Persists the certificate with its private key and returns the stored instance.
    /// </summary>
    X509Certificate2 Add(X509Certificate2 certificate);

    void Remove(string thumbprint);
}

/// <summary>
/// Returns the existing agent certificate, or creates and stores one on first run.
/// </summary>
public sealed class CertificateService
{
    private readonly ICertificateStore _store;
    private readonly Configuration.AgentSettingsStore _settingsStore;
    private readonly TimeProvider _timeProvider;
    private readonly Func<CertificateIdentity> _identityProvider;

    public CertificateService(
        ICertificateStore store,
        Configuration.AgentSettingsStore settingsStore,
        TimeProvider timeProvider,
        Func<CertificateIdentity> identityProvider)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _identityProvider = identityProvider ?? throw new ArgumentNullException(nameof(identityProvider));
    }

    public X509Certificate2 GetOrCreate()
    {
        var settings = _settingsStore.Load();
        var now = _timeProvider.GetUtcNow();

        if (!string.IsNullOrWhiteSpace(settings.CertificateThumbprint))
        {
            var existing = _store.FindByThumbprint(settings.CertificateThumbprint);
            if (existing is not null && existing.HasPrivateKey && IsUsable(existing, now))
            {
                // An existing certificate is always reused, regardless of current IP addresses.
                return existing;
            }

            if (existing is not null)
            {
                _store.Remove(settings.CertificateThumbprint);
            }
        }

        var identity = _identityProvider();
        var certificate = CertificateFactory.Create(identity.DnsNames, identity.IpAddresses, now);
        var stored = _store.Add(certificate);
        _settingsStore.Save(settings with { CertificateThumbprint = stored.Thumbprint });
        return stored;
    }

    private static bool IsUsable(X509Certificate2 certificate, DateTimeOffset nowUtc)
    {
        // Replace only when expired (or about to expire). IP changes never trigger replacement.
        return certificate.NotAfter.ToUniversalTime() > nowUtc.UtcDateTime.AddDays(1);
    }
}
