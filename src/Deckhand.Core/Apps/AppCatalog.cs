using System.Globalization;
using System.Text;

namespace Deckhand.Core.Apps;

/// <summary>A Start Menu shortcut, already read from disk.</summary>
public sealed record ShortcutInfo(string Name, string Target, string Arguments, string WorkingDirectory);

/// <summary>Turns what is found on the PC into entries that can be added to the list.</summary>
public static class AppCatalog
{
    /// <summary>Returns a definition without an id, or null when the shortcut is not a launchable app.</summary>
    public static AppDefinition? FromShortcut(ShortcutInfo shortcut)
    {
        ArgumentNullException.ThrowIfNull(shortcut);
        var target = shortcut.Target.Trim();
        if (!target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            || !Path.IsPathFullyQualified(target)
            || shortcut.Name.Contains("uninstall", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(target).StartsWith("unins", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var arguments = SplitArguments(shortcut.Arguments);
        var name = shortcut.Name.Trim();
        var folder = Path.GetDirectoryName(target) ?? string.Empty;
        if (string.Equals(Path.GetFileName(target), "Update.exe", StringComparison.OrdinalIgnoreCase)
            && arguments is ["--processStart", var process, ..])
        {
            return Entry(name, AppCloseBehavior.MinimizeToTray, new AppLaunchDefinition
            {
                Type = AppLaunchKind.Squirrel,
                UpdateExe = target,
                ProcessStart = process,
            });
        }

        if (Path.GetFileNameWithoutExtension(target).ToLowerInvariant() is "obs64" or "obs32" or "obs")
        {
            return null;
        }

        var workingDirectory = Path.IsPathFullyQualified(shortcut.WorkingDirectory) ? shortcut.WorkingDirectory : folder;
        return Entry(name, AppCloseBehavior.GracefulExit, new AppLaunchDefinition
        {
            // A shortcut with arguments is a particular action of a program, not the program itself.
            Type = arguments.Count == 0 ? AppLaunchKind.Executable : AppLaunchKind.Command,
            Path = target,
            WorkingDirectory = workingDirectory,
            Arguments = arguments,
        });
    }

    public static AppDefinition FromPackage(string name, string aumid) =>
        Entry(name.Trim(), AppCloseBehavior.GracefulExit, new AppLaunchDefinition
        {
            Type = AppLaunchKind.Msix,
            Aumid = aumid,
        });

    /// <summary>A unique lowercase slug for a new entry. "obs" is never produced.</summary>
    public static string CreateId(string name, IEnumerable<string> existing)
    {
        var builder = new StringBuilder();
        foreach (var character in name.Normalize(NormalizationForm.FormD))
        {
            var lower = char.ToLowerInvariant(character);
            if (lower is >= 'a' and <= 'z' || (lower is >= '0' and <= '9' && builder.Length > 0))
            {
                builder.Append(lower);
            }
            else if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark
                && builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var slug = builder.ToString()[..Math.Min(builder.Length, 26)].Trim('-');
        if (slug.Length == 0)
        {
            slug = "item";
        }

        var taken = existing.Append(DefaultAppsConfig.ObsId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var id = slug;
        for (var number = 2; taken.Contains(id); number++)
        {
            id = $"{slug}-{number}";
        }

        return id;
    }

    /// <summary>Splits a shortcut's argument string the way Windows programs usually do.</summary>
    public static IReadOnlyList<string> SplitArguments(string commandLine)
    {
        var arguments = new List<string>();
        var current = new StringBuilder();
        bool quoted = false, pending = false;
        foreach (var character in commandLine)
        {
            if (character == '"')
            {
                quoted = !quoted;
                pending = true;
            }
            else if (char.IsWhiteSpace(character) && !quoted)
            {
                if (pending)
                {
                    arguments.Add(current.ToString());
                    current.Clear();
                    pending = false;
                }
            }
            else
            {
                current.Append(character);
                pending = true;
            }
        }

        if (pending)
        {
            arguments.Add(current.ToString());
        }

        return arguments;
    }

    private static AppDefinition Entry(string name, AppCloseBehavior closeBehavior, AppLaunchDefinition launch) => new()
    {
        Name = name.Length > 64 ? name[..64] : name,
        CloseBehavior = closeBehavior,
        Launch = launch,
    };
}
