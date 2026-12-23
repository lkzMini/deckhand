using System.Text.Json;
using System.Text.Json.Serialization;
using Deckhand.Core.Configuration;

namespace Deckhand.Core.Apps;

public sealed record AppsConfigCreation(AppsConfig Config, IReadOnlyList<string> Warnings);

public sealed record AppsConfigLoadResult(AppsConfig Config, bool Created, IReadOnlyList<string> Warnings);

/// <summary>
/// Loads and persists <c>%LOCALAPPDATA%\Deckhand\apps.json</c>.
/// </summary>
public sealed class AppsConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    private readonly object _gate = new();
    private readonly string _path;

    public AppsConfigStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
    }

    public string FilePath => _path;

    public bool Exists => File.Exists(_path);

    public AppsConfig Load() => AppsConfigValidator.NormalizeAndValidate(LoadTemplate());

    /// <summary>The config as written, with %VAR% paths not expanded. This is what an editor changes.</summary>
    public AppsConfig LoadTemplate()
    {
        lock (_gate)
        {
            if (!File.Exists(_path))
            {
                throw new FileNotFoundException("The Deckhand apps config does not exist.", _path);
            }

            AppsConfig? config;
            try
            {
                var json = File.ReadAllText(_path);
                config = JsonSerializer.Deserialize<AppsConfig>(json, JsonOptions);
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"The apps config '{_path}' is not valid JSON.", ex);
            }

            if (config is null)
            {
                throw new InvalidDataException($"The apps config '{_path}' is empty or invalid.");
            }

            return config;
        }
    }

    /// <summary>
    /// Loads the existing config or creates one with the supplied defaults, atomically written.
    /// </summary>
    public AppsConfigLoadResult LoadOrCreate(Func<AppsConfigCreation> createDefaults)
    {
        ArgumentNullException.ThrowIfNull(createDefaults);

        lock (_gate)
        {
            if (File.Exists(_path))
            {
                Migrate();
                return new AppsConfigLoadResult(Load(), Created: false, Warnings: []);
            }

            var creation = createDefaults() ?? throw new InvalidOperationException("Default apps config was null.");
            if (creation.Config is null)
            {
                throw new InvalidOperationException("Default apps config is missing.");
            }

            // Validate the runtime form, but persist the template with %VAR% paths preserved.
            var normalized = AppsConfigValidator.NormalizeAndValidate(creation.Config);
            var json = JsonSerializer.Serialize(creation.Config, JsonOptions);
            AtomicFile.WriteAllText(_path, json);
            return new AppsConfigLoadResult(
                normalized,
                Created: true,
                Warnings: creation.Warnings ?? []);
        }
    }

    /// <summary>Validates, saves the template as given and returns the expanded runtime form.</summary>
    public AppsConfig Save(AppsConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var template = config with { Version = AppsConfig.CurrentVersion };
        var normalized = AppsConfigValidator.NormalizeAndValidate(template);
        var json = JsonSerializer.Serialize(template, JsonOptions);

        lock (_gate)
        {
            AtomicFile.WriteAllText(_path, json);
        }

        return normalized;
    }

    /// <summary>Upgrades an older file in place and keeps a copy of it.</summary>
    private void Migrate()
    {
        var template = LoadTemplate();
        if (template.Version >= AppsConfig.CurrentVersion)
        {
            return;
        }

        // Validate first, so that a broken file is reported and left untouched.
        AppsConfigValidator.NormalizeAndValidate(template);
        File.Copy(_path, _path + $".v{template.Version}.bak", overwrite: true);
        Save(template);
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true,
            RespectNullableAnnotations = true,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        return options;
    }
}
