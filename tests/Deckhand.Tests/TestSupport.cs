using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Deckhand.Api;
using Deckhand.Core.Apps;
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

internal static class TestApps
{
    public static AppsConfig Create()
    {
        return new AppsConfig
        {
            Apps =
            [
                new AppDefinition
                {
                    Id = "claude",
                    Name = "Claude",
                    Launch = new AppLaunchDefinition
                    {
                        Type = AppLaunchKind.Msix,
                        Aumid = "Claude_pzs8sxrjxfjjc!Claude",
                    },
                    CloseBehavior = AppCloseBehavior.MinimizeToTray,
                    AllowForceClose = true,
                },
                new AppDefinition
                {
                    Id = "whatsapp",
                    Name = "WhatsApp",
                    Launch = new AppLaunchDefinition
                    {
                        Type = AppLaunchKind.Msix,
                        Aumid = "5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App",
                    },
                    CloseBehavior = AppCloseBehavior.MinimizeToTray,
                    AllowForceClose = true,
                },
                new AppDefinition
                {
                    Id = "discord",
                    Name = "Discord",
                    Launch = new AppLaunchDefinition
                    {
                        Type = AppLaunchKind.Squirrel,
                        UpdateExe = @"C:\Test\Discord\Update.exe",
                        ProcessStart = "Discord.exe",
                    },
                    CloseBehavior = AppCloseBehavior.MinimizeToTray,
                    AllowForceClose = true,
                },
                new AppDefinition
                {
                    Id = "obs",
                    Name = "OBS Studio",
                    Launch = new AppLaunchDefinition
                    {
                        Type = AppLaunchKind.Executable,
                        Path = @"C:\Test\obs-studio\bin\64bit\obs64.exe",
                        WorkingDirectory = @"C:\Test\obs-studio\bin\64bit",
                    },
                    CloseBehavior = AppCloseBehavior.GracefulOnly,
                    AllowForceClose = false,
                },
            ],
        };
    }
}

/// <summary>
/// In-memory runtime used by tests. It never starts, closes or terminates real applications.
/// </summary>
internal sealed class FakeAppRuntime : IAppRuntime
{
    private readonly Dictionary<string, bool> _running = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _visibleWindows = new(StringComparer.Ordinal);
    private readonly HashSet<string> _foreground = new(StringComparer.Ordinal);

    public bool StartsOnStart { get; set; } = true;

    public bool BringToFrontSetsForeground { get; set; } = true;

    public bool ActivationSetsForeground { get; set; } = true;

    public bool CanSendGracefulClose { get; set; } = true;

    public bool ExitsOnGracefulClose { get; set; } = true;

    public bool ForceTerminates { get; set; } = true;

    public Exception? StartException { get; set; }

    public Exception? ActivationException { get; set; }

    public int StartCount { get; private set; }

    public int BringToFrontCount { get; private set; }

    public int ActivationCount { get; private set; }

    public int GracefulCloseCount { get; private set; }

    public int ForceTerminateCount { get; private set; }

    public List<string> Calls { get; } = [];

    public void SetRunning(string appId, bool running) => _running[appId] = running;

    public void SetVisibleWindow(string appId, bool visible) => _visibleWindows[appId] = visible;

    public bool IsRunning(AppDefinition app) => _running.GetValueOrDefault(app.Id);

    public void Start(AppDefinition app)
    {
        StartCount++;
        Calls.Add($"start:{app.Id}");
        if (StartException is not null)
        {
            throw StartException;
        }

        if (StartsOnStart)
        {
            _running[app.Id] = true;
        }
    }

    public bool TryBringToFront(AppDefinition app)
    {
        BringToFrontCount++;
        Calls.Add($"front:{app.Id}");
        if (!IsRunning(app))
        {
            return false;
        }

        if (BringToFrontSetsForeground)
        {
            _foreground.Add(app.Id);
        }
        else
        {
            _foreground.Remove(app.Id);
        }

        return true;
    }

    public bool TryActivateExisting(AppDefinition app)
    {
        ActivationCount++;
        Calls.Add($"activate:{app.Id}");
        if (ActivationException is not null)
        {
            throw ActivationException;
        }

        if (ActivationSetsForeground)
        {
            _foreground.Add(app.Id);
        }
        else
        {
            _foreground.Remove(app.Id);
        }

        return true;
    }

    public bool IsInForeground(AppDefinition app) => _foreground.Contains(app.Id);

    public bool HasVisibleMainWindow(AppDefinition app) =>
        _visibleWindows.GetValueOrDefault(app.Id, true);

    public bool TryRequestGracefulClose(AppDefinition app)
    {
        GracefulCloseCount++;
        Calls.Add($"close:{app.Id}");
        if (!CanSendGracefulClose)
        {
            return false;
        }

        if (ExitsOnGracefulClose)
        {
            _running[app.Id] = false;
        }

        return true;
    }

    public void ForceTerminate(AppDefinition app)
    {
        ForceTerminateCount++;
        Calls.Add($"force:{app.Id}");
        if (ForceTerminates)
        {
            _running[app.Id] = false;
        }
    }
}

/// <summary>
/// Hosts the real Kestrel server over HTTPS on a loopback ephemeral port for API integration tests.
/// </summary>
internal sealed class ApiTestHost : IAsyncDisposable
{
    public ApiTestHost(AppsConfig? appsConfig = null, FakeAppRuntime? runtime = null)
    {
        Time = new ManualTimeProvider();
        TempDirectory = new TempDirectory();
        Devices = new DeviceStore(Path.Combine(TempDirectory.Path, "devices.json"), Time);
        Pairing = new PairingService(Devices, Time);
        RateLimiter = new PairingRateLimiter(Time);
        Certificate = CertificateFactory.Create(["localhost"], [IPAddress.Loopback], Time.GetUtcNow());
        FingerprintHex = Fingerprint.ComputeSha256Hex(Certificate);

        AppsConfig = appsConfig ?? TestApps.Create();
        AppRuntime = runtime ?? new FakeAppRuntime();
        AppManager = new AppManager(
            AppsConfig.Apps,
            AppRuntime,
            static (_, _) => Task.CompletedTask);

        var port = GetFreeTcpPort();
        Server = DeckhandServer.Create(new DeckhandServerOptions
        {
            Port = port,
            Certificate = Certificate,
            Devices = Devices,
            Pairing = Pairing,
            RateLimiter = RateLimiter,
            Apps = AppManager,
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

    public AppsConfig AppsConfig { get; }

    public FakeAppRuntime AppRuntime { get; }

    public AppManager AppManager { get; }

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
