namespace Deckhand.Core.Apps;

public sealed record ObsInstall(string ExecutablePath, string WorkingDirectory);

/// <summary>
/// Builds the first-run allowlist. OBS is included only when its classic install was detected.
/// </summary>
public static class DefaultAppsConfig
{
    public const string ClaudeId = "claude";
    public const string WhatsAppId = "whatsapp";
    public const string DiscordId = "discord";
    public const string ObsId = "obs";

    public static AppsConfigCreation Create(ObsInstall? obs)
    {
        var apps = new List<AppDefinition>
        {
            new()
            {
                Id = ClaudeId,
                Name = "Claude",
                Launch = new AppLaunchDefinition
                {
                    Type = AppLaunchKind.Msix,
                    Aumid = "Claude_pzs8sxrjxfjjc!Claude",
                },
                // Claude's bundled behavior keeps it running in the tray when its window closes.
                CloseBehavior = AppCloseBehavior.MinimizeToTray,
                AllowForceClose = true,
            },
            new()
            {
                Id = WhatsAppId,
                Name = "WhatsApp",
                Launch = new AppLaunchDefinition
                {
                    Type = AppLaunchKind.Msix,
                    Aumid = "5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App",
                },
                CloseBehavior = AppCloseBehavior.MinimizeToTray,
                AllowForceClose = true,
            },
            new()
            {
                Id = DiscordId,
                Name = "Discord",
                Launch = new AppLaunchDefinition
                {
                    Type = AppLaunchKind.Squirrel,
                    UpdateExe = @"%LOCALAPPDATA%\Discord\Update.exe",
                    ProcessStart = "Discord.exe",
                },
                CloseBehavior = AppCloseBehavior.MinimizeToTray,
                AllowForceClose = true,
            },
        };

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

        return new AppsConfigCreation(new AppsConfig { Apps = apps }, warnings);
    }
}
