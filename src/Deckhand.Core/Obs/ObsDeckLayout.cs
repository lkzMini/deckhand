using System.Text.Json;
using Deckhand.Core.Configuration;

namespace Deckhand.Core.Obs;

/// <summary>One scene, audio input or action as arranged on the PC.</summary>
/// <param name="Name">The OBS scene or input name, or the action id.</param>
/// <param name="Label">Name shown on devices instead, or null.</param>
public sealed record ObsDeckItem(string Name, string? Label = null, bool Hidden = false);

/// <summary>
/// Which scenes, audio inputs and actions devices show, in which order and under which names.
/// Anything not listed is shown after the listed entries, so new OBS scenes appear by themselves.
/// </summary>
public sealed record ObsDeckLayout
{
    public const int MaxLabelLength = 64;

    public static IReadOnlyList<string> ActionIds { get; } = ["stream", "record", "pause", "streamMode"];

    public IReadOnlyList<ObsDeckItem> Scenes { get; init; } = [];

    public IReadOnlyList<ObsDeckItem> Inputs { get; init; } = [];

    public IReadOnlyList<ObsDeckItem> Actions { get; init; } = [];

    /// <summary>Applies one section of the layout to the live items.</summary>
    public static IReadOnlyList<(T Item, string? Label)> Arrange<T>(
        IEnumerable<T> items,
        Func<T, string> getName,
        IReadOnlyList<ObsDeckItem> layout)
    {
        var positions = new Dictionary<string, (int Position, ObsDeckItem Entry)>(StringComparer.Ordinal);
        for (var index = 0; index < layout.Count; index++)
        {
            positions.TryAdd(layout[index].Name, (index, layout[index]));
        }

        return items
            .Select(item => (Item: item, Found: positions.TryGetValue(getName(item), out var found), Entry: found))
            .Where(row => !row.Found || !row.Entry.Entry.Hidden)
            // OrderBy is stable, so unlisted items keep the order OBS gives them.
            .OrderBy(row => row.Found ? row.Entry.Position : int.MaxValue)
            .Select(row => (row.Item, row.Found ? CleanLabel(row.Entry.Entry.Label) : null))
            .ToList();
    }

    private static string? CleanLabel(string? label)
    {
        var trimmed = label?.Trim();
        return string.IsNullOrEmpty(trimmed) || trimmed.Length > MaxLabelLength || trimmed.Any(char.IsControl)
            ? null
            : trimmed;
    }
}

/// <summary>Stores <c>obsdeck.json</c>. It holds only names, so a damaged file falls back to showing everything.</summary>
public sealed class ObsDeckStore(string path)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
    };

    private readonly object _gate = new();
    private ObsDeckLayout? _cached;

    public ObsDeckLayout Load()
    {
        lock (_gate)
        {
            return _cached ??= Read();
        }
    }

    public void Save(ObsDeckLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        lock (_gate)
        {
            AtomicFile.WriteAllText(path, JsonSerializer.Serialize(layout, JsonOptions));
            _cached = layout;
        }
    }

    private ObsDeckLayout Read()
    {
        try
        {
            var layout = File.Exists(path)
                ? JsonSerializer.Deserialize<ObsDeckLayout>(File.ReadAllText(path), JsonOptions)
                : null;
            return layout is { Scenes: not null, Inputs: not null, Actions: not null }
                && layout.Scenes.Concat(layout.Inputs).Concat(layout.Actions).All(item => item?.Name is not null)
                    ? layout
                    : new ObsDeckLayout();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new ObsDeckLayout();
        }
    }
}
