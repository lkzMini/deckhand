using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using Deckhand.Api;
using Deckhand.Core.Apps;
using Deckhand.Core.Audio;
using Deckhand.Core.Certificates;
using Deckhand.Core.Devices;
using Deckhand.Core.Monitoring;
using Deckhand.Core.Obs;
using Deckhand.Core.Pairing;
using Deckhand.Core.Power;
using Deckhand.Core.Share;
using Deckhand.Core.StreamMode;
using Deckhand.Core.Winget;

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

/// <summary>Reversible stand-in for DPAPI that still hides the plaintext on disk.</summary>
internal sealed class FakeSecretProtector : ISecretProtector
{
    public byte[] Protect(byte[] plaintext) => [0x5A, .. plaintext.Select(value => (byte)(value ^ 0x5A))];

    public byte[] Unprotect(byte[] protectedData) => protectedData is [0x5A, .. var rest]
        ? rest.Select(value => (byte)(value ^ 0x5A)).ToArray()
        : throw new System.Security.Cryptography.CryptographicException("Not protected by this user.");
}

internal sealed class FakeObsProcessProbe : IObsProcessProbe
{
    public bool Running { get; set; } = true;

    public bool IsRunning() => Running;
}

internal sealed class FakeSystemSampler : ISystemSampler
{
    public int Calls { get; private set; }

    public Queue<SystemSample> Samples { get; } = new();

    public SystemSample Sample()
    {
        Calls++;
        return Samples.TryDequeue(out var sample) ? sample : new SystemSample(0, 0, 4, 16, 0, 0, []);
    }
}

internal sealed class FakeGpuReader : IGpuReader
{
    public GpuReading? Reading { get; set; }

    public GpuReading? Read() => Reading;
}

internal sealed class FakeWheaEventReader : IWheaEventReader
{
    public List<WheaEvent> Events { get; } = [];

    public Exception? Failure { get; set; }

    public IReadOnlyList<WheaEvent> Read(DateTimeOffset since, int maximum) =>
        Failure is null
            ? Events.Where(item => item.TimeUtc >= since).Take(maximum).ToList()
            : throw Failure;
}

internal sealed class FakeSensorServiceClient : ISensorServiceClient
{
    public SensorServiceSnapshot? Snapshot { get; set; }

    public Task<SensorServiceSnapshot?> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(Snapshot);
}

internal sealed class FakePowerRuntime : IPowerRuntime
{
    public List<PowerAction> Executed { get; } = [];

    public Exception? Failure { get; set; }

    public void Execute(PowerAction action)
    {
        if (Failure is not null)
        {
            throw Failure;
        }

        Executed.Add(action);
    }
}

/// <summary>A delay that ends only when the test says so.</summary>
internal sealed class ManualDelay
{
    private readonly TaskCompletionSource _elapsed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TimeSpan Requested { get; private set; }

    public Task WaitAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        Requested = delay;
        return _elapsed.Task.WaitAsync(cancellationToken);
    }

    public void Elapse() => _elapsed.TrySetResult();
}

internal sealed class FakeAudioRuntime : IAudioRuntime
{
    public AudioState State { get; set; } = new(new OutputVolume(50, false), false);

    public Exception? Failure { get; set; }

    public List<MediaKey> Keys { get; } = [];

    public AudioState GetState() => Failure is null ? State : throw Failure;

    public void SetVolume(int percent) => State = State with { Output = Output() with { Percent = percent } };

    public void SetOutputMuted(bool muted) => State = State with { Output = Output() with { Muted = muted } };

    public void SetMicrophoneMuted(bool muted) => State = State.MicrophoneMuted is null
        ? throw new AudioDeviceMissingException()
        : State with { MicrophoneMuted = muted };

    public void PressMediaKey(MediaKey key) => Keys.Add(key);

    private OutputVolume Output() => State.Output ?? throw new AudioDeviceMissingException();
}

internal sealed class FakeShareRuntime : IShareRuntime
{
    public List<Uri> Links { get; } = [];

    public string? Clipboard { get; private set; }

    public Exception? Failure { get; set; }

    public void OpenInBrowser(Uri link)
    {
        if (Failure is not null)
        {
            throw Failure;
        }

        Links.Add(link);
    }

    public void SetClipboardText(string text) => Clipboard = text;
}

/// <summary>Never starts winget. Upgrades wait for <see cref="Release"/> when <see cref="Hold"/> is set.</summary>
internal sealed class FakeWingetRunner : IWingetRunner
{
    private readonly SemaphoreSlim _release = new(0);

    public string ListOutput { get; set; } = string.Empty;

    public Dictionary<string, int> ExitCodes { get; } = [];

    public bool Hold { get; set; }

    public System.Collections.Concurrent.ConcurrentQueue<IReadOnlyList<string>> Calls { get; } = new();

    public async Task<WingetRunResult> RunAsync(IReadOnlyList<string> arguments)
    {
        Calls.Enqueue(arguments);
        if (arguments[1] != "--id")
        {
            return new WingetRunResult(0, ListOutput);
        }

        if (Hold)
        {
            await _release.WaitAsync();
        }

        return new WingetRunResult(ExitCodes.GetValueOrDefault(arguments[2]), string.Empty);
    }

    public void Release() => _release.Release();
}

/// <summary>
/// Hosts the real Kestrel server over HTTPS on a loopback ephemeral port for API integration tests.
/// </summary>
internal sealed class ApiTestHost : IAsyncDisposable
{
    public ApiTestHost(AppsConfig? appsConfig = null, FakeAppRuntime? runtime = null, int? obsPort = null)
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
            _ => Task.FromResult(ObsActivity),
            static (_, _) => Task.CompletedTask);

        ObsSettings = new ObsSettingsStore(Path.Combine(TempDirectory.Path, "obs.json"), new FakeSecretProtector());
        ObsProcess = new FakeObsProcessProbe();
        ObsPort = obsPort ?? GetFreeTcpPort();
        Obs = new ObsService(ObsSettings, ObsProcess, Time, ObsPort);
        ObsDeck = new ObsDeckStore(Path.Combine(TempDirectory.Path, "obsdeck.json"));

        Winget = new WingetService(WingetRunner, _ => Task.FromResult(ObsActivity), Time);
        Power = new PowerService(
            PowerRuntime,
            _ => Task.FromResult(ObsActivity),
            () => Winget.GetState().Phase == WingetPhase.Upgrading,
            Time,
            PowerDelay.WaitAsync);
        StreamModeStore = new StreamModeStore(Path.Combine(TempDirectory.Path, "streammode.json"));
        StreamMode = new StreamModeService(StreamModeStore, AppManager, Obs, Time, static (_, _) => Task.CompletedTask);

        var port = GetFreeTcpPort();
        Server = DeckhandServer.Create(new DeckhandServerOptions
        {
            Port = port,
            Certificate = Certificate,
            Devices = Devices,
            Pairing = Pairing,
            RateLimiter = RateLimiter,
            Apps = AppManager,
            Icons = id => id == "obs" ? new AppIcon("v1", [1, 2, 3]) : null,
            ObsDeck = ObsDeck,
            Obs = Obs,
            Monitor = new MonitorService(Sampler, Gpu, Whea, Sensors, Time, static (_, _) => Task.CompletedTask),
            Power = Power,
            Audio = Audio,
            Share = new ShareService(ShareRuntime),
            Winget = Winget,
            StreamMode = StreamMode,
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

    /// <summary>What the app manager is told when it checks OBS before closing it.</summary>
    public ObsActivity ObsActivity { get; set; } = ObsActivity.Idle;

    public FakeSystemSampler Sampler { get; } = new();

    public FakeGpuReader Gpu { get; } = new();

    public FakeWheaEventReader Whea { get; } = new();

    public FakeSensorServiceClient Sensors { get; } = new();

    public FakePowerRuntime PowerRuntime { get; } = new();

    public ManualDelay PowerDelay { get; } = new();

    public PowerService Power { get; }

    public FakeAudioRuntime Audio { get; } = new();

    public FakeShareRuntime ShareRuntime { get; } = new();

    public FakeWingetRunner WingetRunner { get; } = new();

    public WingetService Winget { get; }

    public StreamModeStore StreamModeStore { get; }

    public StreamModeService StreamMode { get; }

    public ObsSettingsStore ObsSettings { get; }

    public FakeObsProcessProbe ObsProcess { get; }

    public int ObsPort { get; }

    public ObsService Obs { get; }

    public ObsDeckStore ObsDeck { get; }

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

    /// <summary>Creates a client that carries the token of a newly paired device.</summary>
    public HttpClient CreateAuthorizedClient()
    {
        var pairing = Pairing.Pair(Pairing.GenerateCode().DisplayCode, "Test client");
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", pairing.Token);
        return client;
    }

    public async ValueTask DisposeAsync()
    {
        await Server.StopAsync(TimeSpan.FromSeconds(2));
        await Server.DisposeAsync();
        await Obs.DisposeAsync();
        Certificate.Dispose();
        TempDirectory.Dispose();
    }

    internal static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
