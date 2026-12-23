using System.Security.Cryptography.X509Certificates;

namespace Deckhand.Core.Certificates;

/// <summary>
/// Stores the agent certificate and its private key in CurrentUser\My, so no elevation is needed.
/// </summary>
public sealed class WindowsCertificateStore : ICertificateStore
{
    private const StoreName StoreName = StoreName.My;
    private const StoreLocation StoreLocation = StoreLocation.CurrentUser;

    public X509Certificate2? FindByThumbprint(string thumbprint)
    {
        using var store = new X509Store(StoreName, StoreLocation);
        store.Open(OpenFlags.ReadOnly);

        var found = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false);
        return found.Count > 0 ? found[0] : null;
    }

    public X509Certificate2 Add(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);

        using var store = new X509Store(StoreName, StoreLocation);
        store.Open(OpenFlags.ReadWrite);
        store.Add(certificate);

        var found = store.Certificates.Find(X509FindType.FindByThumbprint, certificate.Thumbprint, validOnly: false);
        if (found.Count == 0)
        {
            throw new InvalidOperationException("The certificate was added but could not be found in CurrentUser\\My.");
        }

        return found[0];
    }

    public void Remove(string thumbprint)
    {
        using var store = new X509Store(StoreName, StoreLocation);
        store.Open(OpenFlags.ReadWrite);

        var found = store.Certificates.Find(X509FindType.FindByThumbprint, thumbprint, validOnly: false);
        foreach (var certificate in found)
        {
            store.Remove(certificate);
        }
    }
}
