using System.Text.Json;
using Deckhand.Core.Apps;
using Deckhand.Core.Certificates;
using Deckhand.Core.Configuration;
using Deckhand.Core.Devices;
using Deckhand.Core.Obs;
using Deckhand.Core.Pairing;
using Deckhand.Core.StreamMode;

namespace Deckhand.Core.Control;

/// <summary>What the control channel needs from Windows and from the agent process.</summary>
public interface IControlPlatform
{
    string ExecutablePath { get; }

    /// <summary>Why the HTTPS server is not running, or null when it is.</summary>
    string? ServerError { get; }

    FirewallState GetFirewallState(int port);

    NetworkProfileState GetNetworkProfile();

    Task<SensorState> GetSensorStateAsync(CancellationToken cancellationToken);

    IReadOnlyList<string> GetAddresses(int port);

    IReadOnlyList<InstalledApp> ScanApps();

    /// <summary>A definition for a picked program or shortcut, or null when it cannot be added.</summary>
    AppDefinition? ResolveFile(string path);

    byte[]? GetIconPng(AppDefinition app);

    /// <summary>Copies a picked image into the icons folder and returns its file name.</summary>
    string ImportIcon(string path);

    bool GetStartWithWindows();

    void SetStartWithWindows(bool enabled);

    void Restart();
}

public sealed record ControlServiceOptions
{
    public required IControlPlatform Platform { get; init; }

    public required AgentSettingsStore Settings { get; init; }

    public required DeviceStore Devices { get; init; }

    public required PairingService Pairing { get; init; }

    public required string Fingerprint { get; init; }

    public required AppsConfigStore AppsStore { get; init; }

    public required AppManager Apps { get; init; }

    public required ObsService Obs { get; init; }

    public required ObsSettingsStore ObsSettings { get; init; }

    public required ObsDeckStore ObsDeck { get; init; }

    public required StreamModeStore StreamMode { get; init; }

    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}

/// <summary>
/// The single writer behind the Deckhand window. Paths, arguments and addresses enter the configuration
/// only here, from the signed-in user of this PC.
/// </summary>
public sealed class ControlService(ControlServiceOptions options)
{
    private static readonly JsonSerializerOptions Json = ControlWire.Json;

    private readonly Lock _appsGate = new();

    public async Task<object?> HandleAsync(string op, JsonElement? data, CancellationToken cancellationToken)
    {
        var platform = options.Platform;
        switch (op)
        {
            case ControlOps.Status:
                return await GetStatusAsync(cancellationToken).ConfigureAwait(false);

            case ControlOps.PairingStart:
                options.Pairing.GenerateCode();
                return GetPairing();
            case ControlOps.PairingGet:
                return GetPairing();
            case ControlOps.PairingCancel:
                options.Pairing.ClearCode();
                return null;
            case ControlOps.DeviceRevoke:
                options.Devices.Revoke(Read<TextArgument>(data).Value);
                return null;

            case ControlOps.AppsGet:
                return GetApps();
            case ControlOps.AppsSave:
                return SaveApps(Read<AppsView>(data).Apps);
            case ControlOps.AppsScan:
                return new ScanResult(platform.ScanApps());
            case ControlOps.AppsResolve:
                var resolved = platform.ResolveFile(Read<TextArgument>(data).Value)
                    ?? throw new ControlException("not_an_app");
                return new InstalledApp(resolved.Name, resolved);
            case ControlOps.AppsIcon:
                var png = platform.GetIconPng(AppsConfigValidator.Expand(Read<AppDefinition>(data)));
                return new IconView(png is null ? null : Convert.ToBase64String(png));
            case ControlOps.AppsImportIcon:
                return new TextArgument(platform.ImportIcon(Read<TextArgument>(data).Value));

            case ControlOps.DeckGet:
                return await GetDeckAsync(cancellationToken).ConfigureAwait(false);
            case ControlOps.DeckSave:
                SaveDeck(Read<DeckView>(data));
                return null;
            case ControlOps.ObsSetPassword:
                var password = Read<TextArgument>(data).Value;
                if (string.IsNullOrEmpty(password) || password.Length > 256)
                {
                    throw new ControlException("invalid_password");
                }

                options.ObsSettings.SetPassword(password);
                return null;
            case ControlOps.ObsClearPassword:
                options.ObsSettings.ClearPassword();
                return null;
            case ControlOps.ObsSetPath:
                SetObsPath(Read<TextArgument>(data).Value);
                return null;

            case ControlOps.StreamModeGet:
                var stream = options.StreamMode.Load();
                return new StreamModeView(stream?.Scene, stream?.Apps ?? []);
            case ControlOps.StreamModeSave:
                var view = Read<StreamModeView>(data);
                options.StreamMode.Save(new StreamModeSettings(
                    view.Apps,
                    string.IsNullOrWhiteSpace(view.Scene) ? null : view.Scene));
                return null;

            case ControlOps.SettingsGet:
                return new SettingsView(
                    options.Settings.Load().Port,
                    platform.GetStartWithWindows(),
                    options.ObsSettings.GetPassword() is not null,
                    platform.ExecutablePath);
            case ControlOps.SettingsSetStartup:
                platform.SetStartWithWindows(Read<FlagArgument>(data).Value);
                return null;
            case ControlOps.SettingsSetPort:
                var port = Read<NumberArgument>(data).Value;
                if (port is < 1 or > 65535)
                {
                    throw new ControlException("invalid_port");
                }

                options.Settings.Save(options.Settings.Load() with { Port = port });
                return null;
            case ControlOps.GuideDone:
                options.Settings.Save(options.Settings.Load() with { GuideCompleted = true });
                return null;
            case ControlOps.Restart:
                platform.Restart();
                return null;

            default:
                throw new ControlException("unknown_operation");
        }
    }

    public async Task<AgentStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var settings = options.Settings.Load();
        var platform = options.Platform;
        var devices = options.Devices.ListDevices();
        var apps = options.Apps.GetApps();
        var obsConfigured = apps.Any(app => app.Kind == AppKind.Obs);
        var obs = (await options.Obs.GetSnapshotAsync(cancellationToken).ConfigureAwait(false)).Status;
        var checks = StatusEvaluator.Evaluate(new StatusInputs(
            platform.ServerError,
            platform.GetAddresses(settings.Port).FirstOrDefault() ?? $"https://127.0.0.1:{settings.Port}",
            platform.GetFirewallState(settings.Port),
            platform.GetNetworkProfile(),
            obsConfigured,
            obs,
            await platform.GetSensorStateAsync(cancellationToken).ConfigureAwait(false),
            devices.Count));
        return new AgentStatus(
            StatusEvaluator.Overall(checks),
            checks,
            devices,
            settings.GuideCompleted,
            obs == ObsConnectionStatus.Connected,
            apps.Count(app => app.Kind != AppKind.Obs));
    }

    private static T Read<T>(JsonElement? data)
        where T : class =>
        data?.Deserialize<T>(Json) ?? throw new ControlException("invalid_request");

    private PairingView GetPairing()
    {
        var snapshot = options.Pairing.GetSnapshot();
        var port = options.Settings.Load().Port;
        return new PairingView(
            snapshot.State.ToString().ToLowerInvariant(),
            snapshot.DisplayCode,
            snapshot.ExpiresAtUtc is { } expires
                ? Math.Max(0, (int)Math.Ceiling((expires - options.TimeProvider.GetUtcNow()).TotalSeconds))
                : 0,
            snapshot.FailedAttempts,
            Fingerprint.FormatMultiline(options.Fingerprint),
            options.Platform.GetAddresses(port));
    }

    private AppsView GetApps()
    {
        var apps = options.AppsStore.LoadTemplate().Apps;
        return new AppsView(apps.Where(app => !app.IsObs).ToList(), apps.Any(app => app.IsObs));
    }

    private AppsView SaveApps(IReadOnlyList<AppDefinition> edited)
    {
        lock (_appsGate)
        {
            // OBS has its own section, so the edited list never carries it and it is kept as it was.
            if (edited.Any(app => app.IsObs))
            {
                throw new ControlException("obs_not_listable");
            }

            var current = options.AppsStore.LoadTemplate();
            Apply(current with { Apps = [.. current.Apps.Where(app => app.IsObs), .. edited] });
            return GetApps();
        }
    }

    private void SetObsPath(string path)
    {
        if (!Path.IsPathFullyQualified(path)
            || Path.GetFileNameWithoutExtension(path).ToLowerInvariant() is not ("obs64" or "obs32"))
        {
            throw new ControlException("not_obs");
        }

        lock (_appsGate)
        {
            var obs = new AppDefinition
            {
                Id = DefaultAppsConfig.ObsId,
                Name = "OBS Studio",
                CloseBehavior = AppCloseBehavior.GracefulOnly,
                Launch = new AppLaunchDefinition
                {
                    Type = AppLaunchKind.Executable,
                    Path = path,
                    WorkingDirectory = Path.GetDirectoryName(path)!,
                },
            };
            var current = options.AppsStore.LoadTemplate();
            Apply(current with { Apps = [obs, .. current.Apps.Where(app => !app.IsObs)] });
        }
    }

    private void Apply(AppsConfig config)
    {
        try
        {
            options.Apps.Replace(options.AppsStore.Save(config).Apps);
        }
        catch (InvalidDataException ex)
        {
            throw new ControlException("invalid_apps", ex.Message);
        }
    }

    private async Task<DeckView> GetDeckAsync(CancellationToken cancellationToken)
    {
        var snapshot = await options.Obs.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        var layout = options.ObsDeck.Load();
        var state = snapshot.State;
        return new DeckView(
            snapshot.Status,
            Merge(state?.Scenes.Select(scene => (scene.Name, InMixer: true)), layout.Scenes),
            Merge(state?.AudioInputs.Select(input => (input.Name, input.InMixer)), layout.Inputs),
            Merge(ObsDeckLayout.ActionIds.Select(id => (Name: id, InMixer: true)), layout.Actions));
    }

    /// <summary>Saved entries in their order, followed by anything OBS has that was never arranged.</summary>
    private static List<DeckEntry> Merge(
        IEnumerable<(string Name, bool InMixer)>? live,
        IReadOnlyList<ObsDeckItem> layout)
    {
        var present = live?.ToList() ?? [];
        var entries = layout
            .DistinctBy(item => item.Name)
            .Select(item =>
            {
                var match = present.Where(row => row.Name == item.Name).ToList();
                return new DeckEntry(
                    item.Name,
                    item.Label,
                    item.Hidden,
                    match.Count > 0,
                    match.Count > 0 && match[0].InMixer);
            })
            .ToList();
        entries.AddRange(present
            .Where(row => entries.All(entry => entry.Name != row.Name))
            .Select(row => new DeckEntry(row.Name, null, false, true, row.InMixer)));
        return entries;
    }

    private void SaveDeck(DeckView deck)
    {
        // Entries that are only remembered and carry no preference are dropped.
        static List<ObsDeckItem> Items(IReadOnlyList<DeckEntry> entries) => entries
            .Where(entry => entry.Present || entry.Hidden || !string.IsNullOrWhiteSpace(entry.Label))
            .Select(entry => new ObsDeckItem(
                entry.Name,
                string.IsNullOrWhiteSpace(entry.Label) ? null : entry.Label.Trim(),
                entry.Hidden))
            .ToList();

        // Without OBS there is nothing to arrange scenes and inputs from, so keep what was saved.
        var current = options.ObsDeck.Load();
        options.ObsDeck.Save(new ObsDeckLayout
        {
            Scenes = deck.Connection == ObsConnectionStatus.Connected ? Items(deck.Scenes) : current.Scenes,
            Inputs = deck.Connection == ObsConnectionStatus.Connected ? Items(deck.Inputs) : current.Inputs,
            Actions = Items(deck.Actions),
        });
    }
}
