namespace Deckhand.Core.Apps;

public sealed record ObsInstall(string ExecutablePath, string WorkingDirectory);

/// <summary>
/// Builds the first-run config. Nothing is preselected for the user: the only entry is OBS, when its
/// classic install was detected, because the OBS screen needs it to launch and close OBS.
/// </summary>
public static class DefaultAppsConfig
{
    public const string ObsId = "obs";

    public static AppsConfigCreation Create(ObsInstall? obs)
    {
        var apps = new List<AppDefinition>();

        var warnings = new List<string>();
        if (obs is not null
            && !string.IsNullOrWhiteSpace(obs.ExecutablePath)
            && !string.IsNullOrWhiteSpace(obs.WorkingDirectory))
        {
            apps.Add(new AppDefinition
            {
                Id = ObsId,
                Name = "OBS Studio",
                Launch = new AppLaunchDefinition
                {
                    Type = AppLaunchKind.Executable,
                    Path = obs.ExecutablePath,
                    WorkingDirectory = obs.WorkingDirectory,
                },
                // Force close is forbidden for OBS until recording/streaming detection exists.
                CloseBehavior = AppCloseBehavior.GracefulOnly,
                AllowForceClose = false,
            });
        }
        else
        {
            warnings.Add(
                "OBS Studio was not found on this PC (checked Start Menu shortcuts and installed apps), "
                + "so it was left out of apps.json. Add it manually if you install or move OBS.");
        }

        return new AppsConfigCreation(new AppsConfig { Version = AppsConfig.CurrentVersion, Apps = apps }, warnings);
    }
}
