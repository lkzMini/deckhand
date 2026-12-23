using System.Text.RegularExpressions;

namespace Deckhand.Core.Winget;

public sealed record WingetPackage(string Id, string Name, string InstalledVersion, string AvailableVersion);

/// <summary>
/// Reads the table printed by "winget upgrade"; winget has no machine-readable output. Header texts are
/// translated by Windows, so tables are recognized by their dashed line and rows are read from the right.
/// A row that is not fully understood is skipped rather than guessed.
/// </summary>
internal static partial class WingetParser
{
    public static IReadOnlyList<WingetPackage> Parse(string output)
    {
        var packages = new List<WingetPackage>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inTable = false;
        foreach (var rawLine in output.Split('\n'))
        {
            // Progress is drawn by returning to the start of the line; only the last text counts.
            var line = rawLine.TrimEnd('\r');
            line = line[(line.LastIndexOf('\r') + 1)..].TrimEnd();
            if (DashedLine().IsMatch(line))
            {
                inTable = true;
                continue;
            }

            if (!inTable)
            {
                continue;
            }

            if (line.Length == 0)
            {
                inTable = false;
                continue;
            }

            if (ParseRow(line) is { } package && seen.Add(package.Id))
            {
                packages.Add(package);
            }
        }

        return packages;
    }

    private static WingetPackage? ParseRow(string line)
    {
        // A truncated value cannot be used to address a package.
        if (line.Contains('…'))
        {
            return null;
        }

        var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (tokens.Count > 0 && tokens[^1] is "winget" or "msstore")
        {
            tokens.RemoveAt(tokens.Count - 1);
        }

        if (tokens.Count < 4)
        {
            return null;
        }

        var available = tokens[^1];
        var installed = tokens[^2];
        var idIndex = tokens.Count - 3;
        if (tokens[idIndex] is "<" or ">")
        {
            installed = $"{tokens[idIndex]} {installed}";
            idIndex--;
        }

        if (idIndex < 1 || !IsValidId(tokens[idIndex]) || !available.Any(char.IsAsciiDigit))
        {
            return null;
        }

        return new WingetPackage(
            tokens[idIndex],
            string.Join(' ', tokens.Take(idIndex)),
            installed,
            available);
    }

    /// <summary>Publisher.Package ids only: no spaces, no leading dash that winget could read as an option.</summary>
    internal static bool IsValidId(string id) =>
        id.Length <= 128 && PackageId().IsMatch(id) && id.Any(char.IsAsciiLetter);

    [GeneratedRegex(@"^-{20,}$")]
    private static partial Regex DashedLine();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9_+\-]*(\.[A-Za-z0-9_+\-]+){1,7}\z")]
    private static partial Regex PackageId();
}
