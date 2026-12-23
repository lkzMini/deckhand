using System.Text.Json;
using Deckhand.Core.Configuration;

namespace Deckhand.Core.StreamMode;

/// <summary>What stream mode prepares. Chosen on the PC only.</summary>
/// <param name="Apps">Allowlisted app ids to launch besides OBS.</param>
/// <param name="Scene">OBS scene to select, or null to leave it alone.</param>
public sealed record StreamModeSettings(IReadOnlyList<string> Apps, string? Scene);

/// <summary>Stores the stream mode setup in streammode.json.</summary>
public sealed class StreamModeStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly object _gate = new();
    private readonly string _path;

    public StreamModeStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
    }

    /// <summary>Returns null when stream mode was never set up or the file cannot be read.</summary>
    public StreamModeSettings? Load()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path))
                {
                    return null;
                }

                var settings = JsonSerializer.Deserialize<StreamModeSettings>(File.ReadAllText(_path), JsonOptions);
                return settings?.Apps is null ? null : settings;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    public void Save(StreamModeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(settings, JsonOptions));
        }
    }
}
