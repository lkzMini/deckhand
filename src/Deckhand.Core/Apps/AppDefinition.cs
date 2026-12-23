using System.Text.Json.Serialization;

namespace Deckhand.Core.Apps;

public enum AppLaunchKind
{
    Msix,
    Squirrel,
    Executable,
}

public enum AppCloseBehavior
{
    GracefulExit,
    MinimizeToTray,
    GracefulOnly,
}

/// <summary>
/// Local-only launch information for an allowlisted app. Never supplied by clients.
/// </summary>
public sealed record AppLaunchDefinition
{
    public AppLaunchKind Type { get; init; } = AppLaunchKind.Msix;

    /// <summary>Application User Model ID for an MSIX app, e.g. PackageFamilyName!App.</summary>
    public string Aumid { get; init; } = string.Empty;

    /// <summary>Stable Squirrel updater path, expanded from %VAR% when loaded.</summary>
    public string UpdateExe { get; init; } = string.Empty;

    /// <summary>Executable filename passed to the Squirrel updater, e.g. Discord.exe.</summary>
    public string ProcessStart { get; init; } = string.Empty;

    /// <summary>Absolute executable path for a classic install, expanded when loaded.</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>Absolute working directory for a classic install, expanded when loaded.</summary>
    public string WorkingDirectory { get; init; } = string.Empty;
}

public sealed record AppDefinition
{
    public string Id { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    public AppLaunchDefinition Launch { get; init; } = new();

    public AppCloseBehavior CloseBehavior { get; init; } = AppCloseBehavior.GracefulExit;

    public bool AllowForceClose { get; init; }

    /// <summary>
    /// Whether this entry is OBS, by id or by executable, so that a renamed entry keeps its protections.
    /// </summary>
    [JsonIgnore]
    public bool IsObs =>
        string.Equals(Id, "obs", StringComparison.OrdinalIgnoreCase)
        || (Launch.Type == AppLaunchKind.Executable
            && Path.GetFileNameWithoutExtension(Launch.Path).ToLowerInvariant() is "obs64" or "obs32" or "obs");

    /// <summary>
    /// Whether an explicit force close is permitted for this app. OBS is always excluded.
    /// </summary>
    [JsonIgnore]
    public bool CanForceClose =>
        AllowForceClose
        && CloseBehavior != AppCloseBehavior.GracefulOnly
        && !IsObs;
}

public sealed record AppsConfig
{
    public IReadOnlyList<AppDefinition> Apps { get; init; } = [];
}
