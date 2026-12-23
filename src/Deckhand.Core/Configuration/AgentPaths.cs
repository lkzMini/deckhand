using System.Text;

namespace Deckhand.Core.Configuration;

/// <summary>
/// Resolves the on-disk locations used by the agent.
/// </summary>
public sealed class AgentPaths
{
    public AgentPaths(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        RootDirectory = Path.GetFullPath(rootDirectory);
    }

    public string RootDirectory { get; }

    public string SettingsFile => Path.Combine(RootDirectory, "settings.json");

    public string DevicesFile => Path.Combine(RootDirectory, "devices.json");

    public string AppsFile => Path.Combine(RootDirectory, "apps.json");

    public string ObsFile => Path.Combine(RootDirectory, "obs.json");

    public string StreamModeFile => Path.Combine(RootDirectory, "streammode.json");

    public string ObsDeckFile => Path.Combine(RootDirectory, "obsdeck.json");

    public static AgentPaths ForCurrentUser()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new AgentPaths(Path.Combine(localAppData, "Deckhand"));
    }

    public void EnsureRootExists() => Directory.CreateDirectory(RootDirectory);
}

/// <summary>
/// Writes a small file by replacing it atomically in the same directory.
/// </summary>
internal static class AtomicFile
{
    public static void WriteAllText(string path, string content)
    {
        var directory = Path.GetDirectoryName(path)
            ?? throw new ArgumentException("The path must have a parent directory.", nameof(path));
        Directory.CreateDirectory(directory);

        var tempPath = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(tempPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }
}
