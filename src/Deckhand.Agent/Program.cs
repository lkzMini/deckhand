using System.Net;
using Deckhand.Api;
using Deckhand.Core.Apps;
using Deckhand.Core.Certificates;
using Deckhand.Core.Configuration;
using Deckhand.Core.Control;
using Deckhand.Core.Devices;
using Deckhand.Core.Monitoring;
using Deckhand.Core.Network;
using Deckhand.Core.Obs;
using Deckhand.Core.Pairing;
using Deckhand.Core.Power;
using Deckhand.Core.Share;
using Deckhand.Core.StreamMode;
using Deckhand.Core.Winget;

namespace Deckhand.Agent;

internal static class Program
{
    private const string SingleInstanceMutexName = @"Local\Deckhand.Agent.SingleInstance";

    private static bool _restart;

    [STAThread]
    private static void Main()
    {
        using (var mutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var isFirstInstance))
        {
            if (!isFirstInstance)
            {
                // Starting Deckhand again means "show me the window".
                TrayApplicationContext.Open("status");
                return;
            }

            try
            {
                ApplicationConfiguration.Initialize();
                Run();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Get("StartFailed"), ex.Message),
                    "Deckhand",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
            }
            finally
            {
                mutex.ReleaseMutex();
            }
        }

        if (_restart)
        {
            using var process = System.Diagnostics.Process.Start(Environment.ProcessPath!);
        }
    }

    private static void Run()
    {
        var paths = AgentPaths.ForCurrentUser();
        paths.EnsureRootExists();

        var timeProvider = TimeProvider.System;
        var settingsStore = new AgentSettingsStore(paths.SettingsFile);
        var settings = settingsStore.LoadOrCreate();

        var certificateService = new CertificateService(
            new WindowsCertificateStore(),
            settingsStore,
            timeProvider,
            NetworkAddresses.GetCertificateIdentity);

        using var certificate = certificateService.GetOrCreate();

        var devices = new DeviceStore(paths.DevicesFile, timeProvider);
        var pairing = new PairingService(devices, timeProvider);
        var rateLimiter = new PairingRateLimiter(timeProvider);

        var appsStore = new AppsConfigStore(paths.AppsFile);
        var appsLoad = appsStore.LoadOrCreate(() => DefaultAppsConfig.Create(ObsInstallLocator.Locate()));
        var obsSettings = new ObsSettingsStore(paths.ObsFile, new DpapiSecretProtector());
        var obs = new ObsService(obsSettings, new WindowsObsProcessProbe(), timeProvider);
        var apps = new AppManager(appsLoad.Config.Apps, new WindowsAppRuntime(), obs.GetActivityAsync);

        using var gpu = new LibreGpuReader();
        var monitor = new MonitorService(
            new WindowsSystemSampler(),
            gpu,
            new WindowsWheaEventReader(),
            new SensorPipeClient(),
            timeProvider);

        var winget = new WingetService(new WindowsWingetRunner(), obs.GetActivityAsync, timeProvider);
        var power = new PowerService(
            new WindowsPowerRuntime(),
            obs.GetActivityAsync,
            () => winget.GetState().Phase == WingetPhase.Upgrading,
            timeProvider);
        var streamModeStore = new StreamModeStore(paths.StreamModeFile);
        var obsDeck = new ObsDeckStore(paths.ObsDeckFile);
        var icons = new AppIconService(Path.Combine(paths.RootDirectory, "icons"));

        var server = DeckhandServer.Create(new DeckhandServerOptions
        {
            Port = settings.Port,
            Certificate = certificate,
            Devices = devices,
            Pairing = pairing,
            RateLimiter = rateLimiter,
            Apps = apps,
            ObsDeck = obsDeck,
            Icons = id => apps.Find(id) is { } app ? icons.Get(app) : null,
            Obs = obs,
            Monitor = monitor,
            Power = power,
            Audio = new WindowsAudioRuntime(),
            Share = new ShareService(new WindowsShareRuntime()),
            Winget = winget,
            StreamMode = new StreamModeService(streamModeStore, apps, obs, timeProvider),
            TimeProvider = timeProvider,
        });

        TrayApplicationContext? tray = null;
        var platform = new WindowsControlPlatform(icons, () => tray?.InvokeOnUi(() =>
        {
            _restart = true;
            tray.ExitThread();
        }));
        var control = new ControlService(new ControlServiceOptions
        {
            Platform = platform,
            Settings = settingsStore,
            Devices = devices,
            Pairing = pairing,
            Fingerprint = Fingerprint.ComputeSha256Hex(certificate),
            AppsStore = appsStore,
            Apps = apps,
            Obs = obs,
            ObsSettings = obsSettings,
            ObsDeck = obsDeck,
            StreamMode = streamModeStore,
            TimeProvider = timeProvider,
        });
        var controlServer = new ControlServer(control.HandleAsync);

        try
        {
            // A busy port must not leave the user without an icon to tell them why.
            try
            {
                server.StartAsync().GetAwaiter().GetResult();
            }
            catch (IOException ex)
            {
                platform.ServerError = ex.Message;
            }

            controlServer.Start();
            using (tray = new TrayApplicationContext(power, control))
            {
                if (!settingsStore.Load().GuideCompleted)
                {
                    if (devices.ListDevices().Count == 0)
                    {
                        TrayApplicationContext.Open("guide");
                    }
                    else
                    {
                        settingsStore.Save(settingsStore.Load() with { GuideCompleted = true });
                    }
                }

                Application.Run(tray);
            }
        }
        finally
        {
            controlServer.DisposeAsync().AsTask().GetAwaiter().GetResult();
            // Exiting the agent also calls off a pending restart or shutdown.
            power.Cancel();
            server.StopAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            server.DisposeAsync().AsTask().GetAwaiter().GetResult();
            obs.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
