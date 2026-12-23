using System.Net;
using Deckhand.Api;
using Deckhand.Core.Apps;
using Deckhand.Core.Certificates;
using Deckhand.Core.Configuration;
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

    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            MessageBox.Show(
                "Deckhand is already running in the notification area.",
                "Deckhand",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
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
                $"Deckhand could not start.\n\n{ex.Message}",
                "Deckhand",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        finally
        {
            mutex.ReleaseMutex();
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

        var server = DeckhandServer.Create(new DeckhandServerOptions
        {
            Port = settings.Port,
            Certificate = certificate,
            Devices = devices,
            Pairing = pairing,
            RateLimiter = rateLimiter,
            Apps = apps,
            ObsDeck = new ObsDeckStore(paths.ObsDeckFile),
            Obs = obs,
            Monitor = monitor,
            Power = power,
            Audio = new WindowsAudioRuntime(),
            Share = new ShareService(new WindowsShareRuntime()),
            Winget = winget,
            StreamMode = new StreamModeService(streamModeStore, apps, obs, timeProvider),
            TimeProvider = timeProvider,
        });

        try
        {
            server.StartAsync().GetAwaiter().GetResult();
            if (appsLoad.Warnings.Count > 0)
            {
                MessageBox.Show(
                    string.Join(Environment.NewLine + Environment.NewLine, appsLoad.Warnings),
                    "Deckhand",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }

            using var tray = new TrayApplicationContext(
                settings.Port,
                certificate,
                devices,
                pairing,
                obsSettings,
                obs,
                apps,
                streamModeStore,
                power);
            Application.Run(tray);
        }
        finally
        {
            // Exiting the agent also calls off a pending restart or shutdown.
            power.Cancel();
            server.StopAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            server.DisposeAsync().AsTask().GetAwaiter().GetResult();
            obs.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
