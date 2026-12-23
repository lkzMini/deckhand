namespace Deckhand.Core.Apps;

/// <summary>
/// Recognizes processes of a Squirrel-style app that lives in versioned folders next to its updater.
/// Discord has used both <c>app-x.y.z</c> and <c>phoenix-x.y.z</c>, so the folder prefix is not assumed.
/// </summary>
public static class SquirrelProcessMatcher
{
    /// <summary>
    /// True only for the app's own executable directly inside an immediate subfolder of the install
    /// root. The updater and launcher stubs in the root itself never match.
    /// </summary>
    public static bool Matches(AppLaunchDefinition launch, string processPath)
    {
        ArgumentNullException.ThrowIfNull(launch);
        ArgumentNullException.ThrowIfNull(processPath);

        var installRoot = Path.GetDirectoryName(launch.UpdateExe);
        var versionFolder = Path.GetDirectoryName(processPath);
        return !string.IsNullOrWhiteSpace(installRoot)
            && string.Equals(
                Path.GetFileName(processPath),
                launch.ProcessStart,
                StringComparison.OrdinalIgnoreCase)
            && string.Equals(
                Path.GetDirectoryName(versionFolder),
                Path.TrimEndingDirectorySeparator(installRoot),
                StringComparison.OrdinalIgnoreCase);
    }
}
