using System.Runtime.InteropServices;
using Deckhand.Core.Apps;
using Deckhand.Core.Control;

namespace Deckhand.Agent;

/// <summary>Lists what can be added: Start Menu programs and Store apps. It only reads.</summary>
internal static class InstalledAppScanner
{
    public static IReadOnlyList<InstalledApp> Scan()
    {
        var found = new Dictionary<string, AppDefinition>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var folder in new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        })
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
            foreach (var path in Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.lnk", options) : [])
            {
                if (ReadShortcut(path) is { } shortcut
                    && AppCatalog.FromShortcut(Unpin(shortcut)) is { } app
                    && File.Exists(app.Launch.Type == AppLaunchKind.Squirrel ? app.Launch.UpdateExe : app.Launch.Path)
                    // Windows tools and other system entries are noise in this list.
                    && !shortcut.Target.StartsWith(
                        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                        StringComparison.OrdinalIgnoreCase))
                {
                    found.TryAdd(app.Name, app);
                }
            }
        }

        foreach (var (name, aumid) in ListPackages())
        {
            found.TryAdd(name, AppCatalog.FromPackage(name, aumid));
        }

        return found.Values
            .OrderBy(app => app.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(app => new InstalledApp(app.Name, app))
            .ToList();
    }

    /// <summary>A definition for a program or shortcut the user picked, or null.</summary>
    public static AppDefinition? Resolve(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var shortcut = path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
            ? ReadShortcut(path)
            : new ShortcutInfo(Path.GetFileNameWithoutExtension(path), path, string.Empty, string.Empty);
        return shortcut is null ? null : AppCatalog.FromShortcut(Unpin(shortcut));
    }

    /// <summary>
    /// Squirrel apps have shortcuts into a version folder, which stops working at the next update, or to a
    /// stub next to the updater, which is not the running process. Both become the stable updater entry.
    /// </summary>
    private static ShortcutInfo Unpin(ShortcutInfo shortcut)
    {
        var folder = Path.GetDirectoryName(shortcut.Target);
        var name = Path.GetFileName(shortcut.Target);
        if (folder is null || string.Equals(name, "Update.exe", StringComparison.OrdinalIgnoreCase))
        {
            return shortcut;
        }

        var parent = Path.GetDirectoryName(folder);
        var root = IsVersionFolder(folder) && File.Exists(Path.Combine(parent!, "Update.exe")) ? parent
            : File.Exists(Path.Combine(folder, "Update.exe"))
                && Directory.EnumerateDirectories(folder).Any(child =>
                    IsVersionFolder(child) && File.Exists(Path.Combine(child, name)))
                ? folder
                : null;
        return root is null
            ? shortcut
            : shortcut with { Target = Path.Combine(root, "Update.exe"), Arguments = $"--processStart {name}" };
    }

    private static bool IsVersionFolder(string folder) =>
        Path.GetFileName(folder) is var version
        && (version.StartsWith("app-", StringComparison.OrdinalIgnoreCase)
            || version.StartsWith("phoenix-", StringComparison.OrdinalIgnoreCase));

    private static ShortcutInfo? ReadShortcut(string path)
    {
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
            dynamic link = shell.CreateShortcut(path);
            return new ShortcutInfo(
                Path.GetFileNameWithoutExtension(path),
                (string)link.TargetPath,
                (string)link.Arguments,
                (string)link.WorkingDirectory);
        }
        catch (Exception ex) when (ex is COMException or ArgumentException
            or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return null;
        }
    }

    private static List<(string Name, string Aumid)> ListPackages()
    {
        var packages = new List<(string, string)>();
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            foreach (dynamic item in shell.NameSpace("shell:AppsFolder").Items())
            {
                string id = item.Path;
                // Store apps have ids of the form PackageFamilyName!App.
                var separator = id.IndexOf('!');
                if (separator > 0 && id[..separator].Contains('_') && !id.Contains('\\'))
                {
                    packages.Add(((string)item.Name, id));
                }
            }
        }
        catch (Exception ex) when (ex is COMException or ArgumentException
            or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
        }

        return packages;
    }
}
