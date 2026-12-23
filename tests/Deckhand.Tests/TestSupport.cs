using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Deckhand.Api;
using Deckhand.Core.Certificates;
using Deckhand.Core.Devices;
using Deckhand.Core.Pairing;

namespace Deckhand.Tests;

internal sealed class ManualTimeProvider : TimeProvider
{
    private DateTimeOffset _now;

    public ManualTimeProvider(DateTimeOffset? startUtc = null)
    {
        _now = startUtc ?? new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    }

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now = _now.Add(by);
}

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "DeckhandTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal sealed class InMemoryCertificateStore : ICertificateStore
{
    private readonly Dictionary<string, X509Certificate2> _certificates = new(StringComparer.OrdinalIgnoreCase);

    public int AddCount { get; private set; }

    public List<string> Removed { get; } = [];

    public X509Certificate2? FindByThumbprint(string thumbprint) => _certificates.GetValueOrDefault(thumbprint);

    public X509Certificate2 Add(X509Certificate2 certificate)
    {
        AddCount++;
        _certificates[certificate.Thumbprint] = certificate;
        return certificate;
    }

    public void Remove(string thumbprint)
    {
        Removed.Add(thumbprint);
        _certificates.Remove(thumbprint);
    }
}

/// <summary>
/// Hosts the real Kestrel server over HTTPS on a loopback ephemeral port for API integration tests.
/// </summary>
internal sealed class ApiTestHost : IAsyncDisposable
{
    public ApiTestHost()
    {
        Time = new ManualTimeProvider();
        TempDirectory = new TempDirectory();
        Devices = new DeviceStore(Path.Combine(TempDirectory.Path, "devices.json"), Time);
        Pairing = new PairingService(Devices, Time);
        RateLimiter = new PairingRateLimiter(Time);
        Certificate = CertificateFactory.Create(["localhost"], [IPAddress.Loopback], Time.GetUtcNow());
        FingerprintHex = Fingerprint.ComputeSha256Hex(Certificate);

        var port = GetFreeTcpPort();
        Server = DeckhandServer.Create(new DeckhandServerOptions
        {
            Port = port,
            Certificate = Certificate,
            Devices = Devices,
            Pairing = Pairing,
            RateLimiter = RateLimiter,
            TimeProvider = Time,
            AgentName = "Deckhand Agent",
            Version = "0.1.0-test",
        });
        Server.StartAsync().GetAwaiter().GetResult();
        BaseAddress = new Uri($"https://127.0.0.1:{port}");
    }

    public ManualTimeProvider Time { get; }

    public TempDirectory TempDirectory { get; }

    public DeviceStore Devices { get; }

    public PairingService Pairing { get; }

    public PairingRateLimiter RateLimiter { get; }

    public X509Certificate2 Certificate { get; }

    public string FingerprintHex { get; }

    public DeckhandServer Server { get; }

    public Uri BaseAddress { get; }

    public HttpClient CreateClient()
    {
        var expectedFingerprint = FingerprintHex;
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    Fingerprint.ComputeSha256Hex(certificate),
                    expectedFingerprint,
                    StringComparison.Ordinal),
        };

        return new HttpClient(handler)
        {
            BaseAddress = BaseAddress,
            Timeout = TimeSpan.FromSeconds(10),
        };
    }

    public async ValueTask DisposeAsync()
    {
        await Server.StopAsync(TimeSpan.FromSeconds(2));
        await Server.DisposeAsync();
        Certificate.Dispose();
        TempDirectory.Dispose();
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
