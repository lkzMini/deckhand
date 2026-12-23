using System.Text.Json;

namespace Deckhand.Core.Configuration;

/// <summary>
/// Loads and persists <see cref="AgentSettings"/>. All writes are atomic.
/// </summary>
public sealed class AgentSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly object _gate = new();
    private readonly string _path;

    public AgentSettingsStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
    }

    public string FilePath => _path;

    /// <summary>
    /// Loads the settings file, creating it with defaults on first run.
    /// </summary>
    public AgentSettings LoadOrCreate()
    {
        lock (_gate)
        {
            if (!File.Exists(_path))
            {
                var defaults = new AgentSettings();
                SaveCore(defaults);
                return defaults;
            }

            return LoadCore();
        }
    }

    public AgentSettings Load()
    {
        lock (_gate)
        {
            if (!File.Exists(_path))
            {
                throw new FileNotFoundException("The Deckhand settings file does not exist.", _path);
            }

            return LoadCore();
        }
    }

    public void Save(AgentSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Validate(settings);

        lock (_gate)
        {
            SaveCore(settings);
        }
    }

    private AgentSettings LoadCore()
    {
        AgentSettings? settings;
        try
        {
            var json = File.ReadAllText(_path);
            settings = JsonSerializer.Deserialize<AgentSettings>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The Deckhand settings file '{_path}' is not valid JSON.", ex);
        }

        if (settings is null)
        {
            throw new InvalidDataException($"The Deckhand settings file '{_path}' is empty or invalid.");
        }

        Validate(settings);
        return settings;
    }

    private void SaveCore(AgentSettings settings)
    {
        Validate(settings);
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        AtomicFile.WriteAllText(_path, json);
    }

    private static void Validate(AgentSettings settings)
    {
        if (settings.Port is < 1 or > 65535)
        {
            throw new InvalidDataException(
                $"The configured port {settings.Port} is invalid. Use a port between 1 and 65535.");
        }
    }
}
