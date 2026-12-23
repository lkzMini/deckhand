using System.Reflection;
using System.Runtime.InteropServices;
using Deckhand.Core.Apps;
using Microsoft.Win32;

namespace Deckhand.Agent;

/// <summary>
/// Finds a classic OBS Studio installation when generating the default apps config.
/// Never hardcodes a machine-specific drive or path.
/// </summary>
internal static class ObsInstallLocator
{
    public static ObsInstall? Locate()
    {
        var fromShortcut = LocateFromStartMenuShortcuts();
        if (fromShortcut is not null)
        {
            return fromShortcut;
        }

        var fromRegistry = LocateFromUninstallRegistry();
        if (fromRegistry is not null)
        {
            return fromRegistry;
        }

        return LocateFromStandardLocations();
    }

    private static ObsInstall? LocateFromStartMenuShortcuts()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
        };

        var candidates = new List<string>();
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            {
                continue;
            }

            try
            {
                candidates.AddRange(
                    Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories)
                        .Where(path => Path.GetFileName(path).Contains("obs", StringComparison.OrdinalIgnoreCase)));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        foreach (var shortcut in candidates
            .OrderByDescending(path => Path.GetFileName(path).Equals("obs64.lnk", StringComparison.OrdinalIgnoreCase))
            .ThenBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            if (!TryResolveShortcut(shortcut, out var targetPath, out var workingDirectory))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(targetPath)
                || !File.Exists(targetPath)
                || !string.Equals(Path.GetFileName(targetPath), "obs64.exe", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var directory = !string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory)
                ? workingDirectory
                : Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                return new ObsInstall(Path.GetFullPath(targetPath), Path.GetFullPath(directory));
            }
        }

        return null;
    }

    private static bool TryResolveShortcut(string shortcutPath, out string? targetPath, out string? workingDirectory)
    {
        targetPath = null;
        workingDirectory = null;

        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null)
        {
            return false;
        }

        object? shell = null;
        object? shortcut = null;
        try
        {
            shell = Activator.CreateInstance(shellType);
            if (shell is null)
            {
                return false;
            }

            shortcut = shellType.InvokeMember(
                "CreateShortcut",
                System.Reflection.BindingFlags.InvokeMethod,
                binder: null,
                target: shell,
                args: [shortcutPath]);
            if (shortcut is null)
            {
                return false;
            }

            targetPath = shortcut.GetType().InvokeMember(
                "TargetPath",
                System.Reflection.BindingFlags.GetProperty,
                binder: null,
                target: shortcut,
                args: null) as string;
            workingDirectory = shortcut.GetType().InvokeMember(
                "WorkingDirectory",
                System.Reflection.BindingFlags.GetProperty,
                binder: null,
                target: shortcut,
                args: null) as string;
            return true;
        }
        catch (Exception ex) when (ex is COMException or MissingMethodException or TargetInvocationException)
        {
            return false;
        }
        finally
        {
            if (shortcut is not null && Marshal.IsComObject(shortcut))
            {
                Marshal.FinalReleaseComObject(shortcut);
            }

            if (shell is not null && Marshal.IsComObject(shell))
            {
                Marshal.FinalReleaseComObject(shell);
            }
        }
    }

    private static ObsInstall? LocateFromUninstallRegistry()
    {
        var hives = new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine };
        var views = new[] { RegistryView.Registry64, RegistryView.Registry32 };

        foreach (var hive in hives)
        {
            foreach (var view in views)
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = baseKey.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (uninstall is null)
                {
                    continue;
                }

                foreach (var name in uninstall.GetSubKeyNames())
                {
                    try
                    {
                        using var entry = uninstall.OpenSubKey(name);
                        if (entry is null)
                        {
                            continue;
                        }

                        var displayName = entry.GetValue("DisplayName") as string;
                        if (string.IsNullOrWhiteSpace(displayName)
                            || !displayName.Contains("OBS Studio", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var installLocation = entry.GetValue("InstallLocation") as string;
                        var install = FromInstallDirectory(installLocation);
                        if (install is not null)
                        {
                            return install;
                        }
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
            }
        }

        return null;
    }

    private static ObsInstall? LocateFromStandardLocations()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
        };

        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            var install = FromInstallDirectory(Path.Combine(root, "obs-studio"));
            if (install is not null)
            {
                return install;
            }
        }

        return null;
    }

    private static ObsInstall? FromInstallDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return null;
        }

        var binDirectory = Path.Combine(directory, "bin", "64bit");
        var executable = Path.Combine(binDirectory, "obs64.exe");
        if (!File.Exists(executable))
        {
            return null;
        }

        return new ObsInstall(Path.GetFullPath(executable), Path.GetFullPath(binDirectory));
    }
}
