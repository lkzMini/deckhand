using System.Text.Json;
using Deckhand.Core.Apps;
using Deckhand.Core.Configuration;
using Deckhand.Core.Control;
using Deckhand.Core.Devices;
using Deckhand.Core.Obs;
using Deckhand.Core.Pairing;
using Deckhand.Core.StreamMode;

namespace Deckhand.Tests;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class ControlTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly FakeControlPlatform _platform = new();

    public void Dispose() => _temp.Dispose();

    private string In(string name) => Path.Combine(_temp.Path, name);

    private (ControlService Service, AppManager Apps) Create()
    {
        var time = new ManualTimeProvider();
        var devices = new DeviceStore(In("devices.json"), time);
        var appsStore = new AppsConfigStore(In("apps.json"));
        var config = appsStore.LoadOrCreate(() => DefaultAppsConfig.Create(
            new ObsInstall(@"C:\obs\bin\64bit\obs64.exe", @"C:\obs\bin\64bit"))).Config;
        var apps = new AppManager(config.Apps, new FakeAppRuntime(), _ => Task.FromResult(ObsActivity.NotRunning));
        var settings = new AgentSettingsStore(In("settings.json"));
        settings.LoadOrCreate();
        var obsSettings = new ObsSettingsStore(In("obs.json"), new FakeSecretProtector());
        var service = new ControlService(new ControlServiceOptions
        {
            Platform = _platform,
            Settings = settings,
            Devices = devices,
            Pairing = new PairingService(devices, time),
            Fingerprint = new string('A', 64),
            AppsStore = appsStore,
            Apps = apps,
            Obs = new ObsService(obsSettings, new FakeObsProcessProbe(), time, ApiTestHost.GetFreeTcpPort()),
            ObsSettings = obsSettings,
            ObsDeck = new ObsDeckStore(In("obsdeck.json")),
            StreamMode = new StreamModeStore(In("streammode.json")),
            TimeProvider = time,
        });
        return (service, apps);
    }

    private static Task<object?> Call(ControlService service, string op, object? data = null) => service.HandleAsync(
        op,
        data is null ? null : JsonSerializer.SerializeToElement(data, data.GetType(), ControlWire.Json),
        CancellationToken.None);

    [Fact]
    public async Task Channel_CarriesRequestsAndErrorsForTheCurrentUser()
    {
        var name = "Deckhand.Test." + Guid.NewGuid().ToString("N");
        await using var server = new ControlServer(
            (op, data, _) => op == "echo"
                ? Task.FromResult<object?>(new TextArgument(data!.Value.GetProperty("value").GetString()!))
                : throw new ControlException("unknown_operation"),
            name);
        server.Start();
        var client = new ControlClient(name);

        Assert.Equal("hi", (await client.SendAsync<TextArgument>("echo", new TextArgument("hi"))).Value);
        Assert.Equal("again", (await client.SendAsync<TextArgument>("echo", new TextArgument("again"))).Value);
        var error = await Assert.ThrowsAsync<ControlException>(() => client.SendAsync("nope"));
        Assert.Equal("unknown_operation", error.ErrorCode);
    }

    [Fact]
    public async Task SavedApps_AreLiveKeepTemplatesAndNeverTouchObs()
    {
        var (service, apps) = Create();
        var folder = new AppDefinition
        {
            Id = "videos",
            Name = "Videos",
            Launch = new() { Type = AppLaunchKind.Folder, Path = @"%USERPROFILE%\Videos" },
        };

        var view = (AppsView)(await Call(service, ControlOps.AppsSave, new AppsView([folder], false)))!;

        Assert.True(view.ObsConfigured);
        Assert.Equal(@"%USERPROFILE%\Videos", Assert.Single(view.Apps).Launch.Path);
        Assert.Equal(["obs", "videos"], apps.GetApps().Select(app => app.Id));

        var obs = folder with { Id = "obs" };
        var refused = await Assert.ThrowsAsync<ControlException>(
            () => Call(service, ControlOps.AppsSave, new AppsView([obs], false)));
        Assert.Equal("obs_not_listable", refused.ErrorCode);
        var invalid = await Assert.ThrowsAsync<ControlException>(() => Call(
            service,
            ControlOps.AppsSave,
            new AppsView([folder with { Launch = new() { Type = AppLaunchKind.Url, Url = "file:///c:/" } }], false)));
        Assert.Equal("invalid_apps", invalid.ErrorCode);
        Assert.Equal(["obs", "videos"], apps.GetApps().Select(app => app.Id));
    }

    [Fact]
    public async Task Deck_KeepsScenesWhileObsIsClosed()
    {
        var (service, _) = Create();
        new ObsDeckStore(In("obsdeck.json")).Save(new ObsDeckLayout { Scenes = [new("Game", "Play")] });

        var deck = (DeckView)(await Call(service, ControlOps.DeckGet))!;
        Assert.Equal(("Game", "Play", false), (deck.Scenes[0].Name, deck.Scenes[0].Label, deck.Scenes[0].Present));
        await Call(service, ControlOps.DeckSave, deck with
        {
            Scenes = [],
            Actions = deck.Actions.Select(entry => entry with { Hidden = entry.Name == "pause" }).ToList(),
        });

        var saved = new ObsDeckStore(In("obsdeck.json")).Load();
        Assert.Equal("Play", Assert.Single(saved.Scenes).Label);
        Assert.True(saved.Actions.Single(item => item.Name == "pause").Hidden);
    }

    [Fact]
    public async Task Status_ReportsTheWorstProblem()
    {
        var (service, _) = Create();
        _platform.Firewall = FirewallState.NoRule;

        var status = await service.GetStatusAsync();

        Assert.Equal(CheckSeverity.Warning, status.Overall);
        Assert.Equal("no_rule", status.Checks.Single(check => check.Id == "firewall").Code);
        Assert.Equal("unavailable", status.Checks.Single(check => check.Id == "obs").Code);

        _platform.ServerError = "Address in use.";
        Assert.Equal(CheckSeverity.Error, (await service.GetStatusAsync()).Overall);
    }

    [Fact]
    public void Catalog_MapsShortcutsAndMakesUniqueIds()
    {
        var squirrel = AppCatalog.FromShortcut(
            new("Chat", @"C:\Users\a\Chat\Update.exe", "--processStart Chat.exe", ""))!;
        Assert.Equal((AppLaunchKind.Squirrel, "Chat.exe"), (squirrel.Launch.Type, squirrel.Launch.ProcessStart));

        var program = AppCatalog.FromShortcut(new("Tool", @"C:\Tool\tool.exe", "", ""))!;
        Assert.Equal((AppLaunchKind.Executable, @"C:\Tool"), (program.Launch.Type, program.Launch.WorkingDirectory));

        var action = AppCatalog.FromShortcut(new("Web app", @"C:\B\b.exe", "--app=\"a b\" -x", ""))!;
        Assert.Equal(AppLaunchKind.Command, action.Launch.Type);
        Assert.Equal(["--app=a b", "-x"], action.Launch.Arguments);

        Assert.Null(AppCatalog.FromShortcut(new("Uninstall Tool", @"C:\Tool\tool.exe", "", "")));
        Assert.Null(AppCatalog.FromShortcut(new("Notes", @"C:\Tool\readme.txt", "", "")));
        Assert.Null(AppCatalog.FromShortcut(new("OBS", @"C:\obs\obs64.exe", "--startstreaming", "")));

        Assert.Equal("cafe-player", AppCatalog.CreateId("Café  Player!", []));
        Assert.Equal("obs-2", AppCatalog.CreateId("OBS", []));
        Assert.Equal("item-2", AppCatalog.CreateId("***", ["item"]));
    }

    private sealed class FakeControlPlatform : IControlPlatform
    {
        public string ExecutablePath => @"C:\Deckhand\Deckhand.Agent.exe";

        public string? ServerError { get; set; }

        public FirewallState Firewall { get; set; } = FirewallState.Allowed;

        public FirewallState GetFirewallState(int port) => Firewall;

        public NetworkProfileState GetNetworkProfile() => NetworkProfileState.Private;

        public Task<SensorState> GetSensorStateAsync(CancellationToken cancellationToken) =>
            Task.FromResult(SensorState.NotInstalled);

        public IReadOnlyList<string> GetAddresses(int port) => [$"https://192.0.2.1:{port}"];

        public IReadOnlyList<InstalledApp> ScanApps() => [];

        public AppDefinition? ResolveFile(string path) => null;

        public byte[]? GetIconPng(AppDefinition app) => null;

        public string ImportIcon(string path) => "icon.png";

        public bool GetStartWithWindows() => false;

        public void SetStartWithWindows(bool enabled)
        {
        }

        public void Restart()
        {
        }
    }
}
