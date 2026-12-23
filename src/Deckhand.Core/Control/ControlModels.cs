using Deckhand.Core.Apps;
using Deckhand.Core.Devices;
using Deckhand.Core.Obs;

namespace Deckhand.Core.Control;

/// <summary>
/// Operations of the local control channel between the tray agent and the Deckhand window. The channel is
/// only for the signed-in user on this PC; paired devices have no access to it.
/// </summary>
public static class ControlOps
{
    public const string Status = "status";
    public const string PairingStart = "pairing.start";
    public const string PairingGet = "pairing.get";
    public const string PairingCancel = "pairing.cancel";
    public const string DeviceRevoke = "devices.revoke";
    public const string AppsGet = "apps.get";
    public const string AppsSave = "apps.save";
    public const string AppsScan = "apps.scan";
    public const string AppsResolve = "apps.resolve";
    public const string AppsIcon = "apps.icon";
    public const string AppsImportIcon = "apps.importIcon";
    public const string DeckGet = "deck.get";
    public const string DeckSave = "deck.save";
    public const string ObsSetPassword = "obs.setPassword";
    public const string ObsClearPassword = "obs.clearPassword";
    public const string ObsSetPath = "obs.setPath";
    public const string StreamModeGet = "streamMode.get";
    public const string StreamModeSave = "streamMode.save";
    public const string SettingsGet = "settings.get";
    public const string SettingsSetStartup = "settings.setStartup";
    public const string SettingsSetPort = "settings.setPort";
    public const string GuideDone = "guide.done";
    public const string Restart = "agent.restart";
}

/// <summary>A single value: an id, a path or a password.</summary>
public sealed record TextArgument(string Value);

public sealed record FlagArgument(bool Value);

public sealed record NumberArgument(int Value);

/// <summary>How serious a check is, in increasing order. The tray icon shows the worst one.</summary>
public enum CheckSeverity
{
    Ok,
    Info,
    Warning,
    Error,
}

/// <summary>One line of the status page. The window turns <see cref="Code"/> into text and a fix.</summary>
public sealed record StatusCheck(string Id, CheckSeverity Severity, string Code, string? Detail = null);

public sealed record AgentStatus(
    CheckSeverity Overall,
    IReadOnlyList<StatusCheck> Checks,
    IReadOnlyList<DeviceInfo> Devices,
    bool GuideCompleted,
    bool ObsConnected,
    int AppCount);

/// <param name="State">none, active, expired, invalidated or consumed.</param>
public sealed record PairingView(
    string State,
    string? Code,
    int SecondsRemaining,
    int FailedAttempts,
    string Fingerprint,
    IReadOnlyList<string> Addresses);

/// <param name="Apps">The entries devices show, as saved (paths not expanded). OBS is not among them.</param>
public sealed record AppsView(IReadOnlyList<AppDefinition> Apps, bool ObsConfigured);

/// <summary>An app found on this PC that can be added.</summary>
public sealed record InstalledApp(string Name, AppDefinition Definition);

public sealed record ScanResult(IReadOnlyList<InstalledApp> Apps);

public sealed record IconView(string? PngBase64);

/// <summary>A scene or audio input as it can be arranged.</summary>
/// <param name="Present">Whether OBS has it now; otherwise it is only remembered from the layout.</param>
public sealed record DeckEntry(string Name, string? Label, bool Hidden, bool Present, bool InMixer = true);

public sealed record DeckView(
    ObsConnectionStatus Connection,
    IReadOnlyList<DeckEntry> Scenes,
    IReadOnlyList<DeckEntry> Inputs,
    IReadOnlyList<DeckEntry> Actions);

public sealed record StreamModeView(string? Scene, IReadOnlyList<string> Apps);

public sealed record SettingsView(int Port, bool StartWithWindows, bool ObsPasswordSaved, string ExecutablePath);
