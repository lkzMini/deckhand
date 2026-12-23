using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Deckhand.Core.Apps;
using Deckhand.Core.Share;

namespace Deckhand.Agent;

/// <summary>
/// Windows implementation of <see cref="IAppRuntime"/>: process/window inspection, pinned app
/// launches, graceful WM_CLOSE and explicit termination of app-owned processes only.
/// </summary>
internal sealed class WindowsAppRuntime : IAppRuntime
{
    private const int SwShow = 5;
    private const int SwRestore = 9;
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const uint WmClose = 0x0010;
    private const uint GaRootOwner = 3;
    private const int ErrorSuccess = 0;
    private const int ErrorInsufficientBuffer = 122;

    public bool IsRunning(AppDefinition app) => GetTargetProcessIds(app).Count > 0;

    public void Start(AppDefinition app)
    {
        switch (app.Launch.Type)
        {
            case AppLaunchKind.Msix:
                ActivateMsix(app.Launch.Aumid);
                break;
            case AppLaunchKind.Squirrel:
                StartSquirrelLauncher(app);
                break;
            case AppLaunchKind.Executable:
                StartExecutable(app);
                break;
            case AppLaunchKind.Command:
                StartCommand(app);
                break;
            case AppLaunchKind.Folder:
                OpenWithExplorer(app.Launch.Path);
                break;
            case AppLaunchKind.Url:
                OpenUrl(app.Launch.Url);
                break;
            default:
                throw new InvalidOperationException($"Unsupported launch type for '{app.Id}'.");
        }
    }

    public bool TryBringToFront(AppDefinition app)
    {
        var processIds = GetTargetProcessIds(app);
        if (processIds.Count == 0)
        {
            return false;
        }

        // Executable apps such as OBS are only restored/foregrounded, including when hidden to tray.
        // Packaged apps and Squirrel apps use their normal activation path when hidden.
        var requireVisible = app.Launch.Type != AppLaunchKind.Executable;
        var window = FindBestMainWindow(processIds, requireVisible);
        if (window == IntPtr.Zero)
        {
            return false;
        }

        if (IsIconic(window))
        {
            ShowWindow(window, SwRestore);
        }
        else if (!IsWindowVisible(window))
        {
            ShowWindow(window, SwShow);
        }

        BringWindowToTop(window);
        SetForegroundWindow(window);
        return true;
    }

    public bool TryActivateExisting(AppDefinition app)
    {
        switch (app.Launch.Type)
        {
            case AppLaunchKind.Msix:
                ActivateMsix(app.Launch.Aumid);
                return true;
            case AppLaunchKind.Squirrel:
                StartSquirrelLauncher(app);
                return true;
            default:
                // Never launch a second copy of a classic executable app just to surface it.
                return false;
        }
    }

    public bool IsInForeground(AppDefinition app)
    {
        var processIds = GetTargetProcessIds(app);
        if (processIds.Count == 0)
        {
            return false;
        }

        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            return false;
        }

        GetWindowThreadProcessId(foreground, out var foregroundProcessId);
        if (processIds.Contains((int)foregroundProcessId))
        {
            return true;
        }

        var rootOwner = GetAncestor(foreground, GaRootOwner);
        if (rootOwner == IntPtr.Zero)
        {
            return false;
        }

        GetWindowThreadProcessId(rootOwner, out var rootProcessId);
        return processIds.Contains((int)rootProcessId);
    }

    public bool HasVisibleMainWindow(AppDefinition app)
    {
        var processIds = GetTargetProcessIds(app);
        return processIds.Count > 0 && FindBestMainWindow(processIds, requireVisible: true) != IntPtr.Zero;
    }

    public bool TryRequestGracefulClose(AppDefinition app)
    {
        var processIds = GetTargetProcessIds(app);
        if (processIds.Count == 0)
        {
            return false;
        }

        var window = FindBestMainWindow(processIds, requireVisible: false);
        if (window == IntPtr.Zero)
        {
            return false;
        }

        return PostMessage(window, WmClose, IntPtr.Zero, IntPtr.Zero);
    }

    public void ForceTerminate(AppDefinition app)
    {
        foreach (var processId in GetTargetProcessIds(app))
        {
            try
            {
                using var process = Process.GetProcessById(processId);
                process.Kill();
            }
            catch (ArgumentException)
            {
                // Exited before termination.
            }
            catch (InvalidOperationException)
            {
                // Exited before termination.
            }
            catch (Win32Exception)
            {
                // Access denied or already gone; the manager verifies that the app actually stopped.
            }
        }
    }

    private static HashSet<int> GetTargetProcessIds(AppDefinition app)
    {
        var result = new HashSet<int>();
        var msixInstallLocation = app.Launch.Type == AppLaunchKind.Msix
            ? ResolveMsixInstallLocation(app)
            : null;
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var path = TryGetProcessPath(process);
                if (path is not null && MatchesProcess(app, path, msixInstallLocation))
                {
                    result.Add(process.Id);
                }
            }
            finally
            {
                process.Dispose();
            }
        }

        return result;
    }

    private static string? ResolveMsixInstallLocation(AppDefinition app)
    {
        if (app.Launch.Type != AppLaunchKind.Msix)
        {
            return null;
        }

        var packageFamilyName = app.Launch.Aumid.Split('!', 2)[0];
        return ResolvePackageInstallLocation(packageFamilyName);
    }

    private static string? TryGetProcessPath(Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool MatchesProcess(
        AppDefinition app,
        string processPath,
        string? msixInstallLocation)
    {
        switch (app.Launch.Type)
        {
            case AppLaunchKind.Msix:
                var packageFamilyName = app.Launch.Aumid.Split('!', 2)[0];
                if (!string.IsNullOrWhiteSpace(msixInstallLocation))
                {
                    return IsUnderDirectory(processPath, msixInstallLocation);
                }

                // Fallback still excludes Claude Code CLI processes outside WindowsApps.
                return processPath.Contains(
                    $"\\WindowsApps\\{packageFamilyName}_",
                    StringComparison.OrdinalIgnoreCase);

            case AppLaunchKind.Squirrel:
                return SquirrelProcessMatcher.Matches(app.Launch, processPath);

            case AppLaunchKind.Executable:
                return string.Equals(
                    Path.GetFullPath(processPath),
                    app.Launch.Path,
                    StringComparison.OrdinalIgnoreCase);

            default:
                return false;
        }
    }

    private static bool IsUnderDirectory(string path, string directory)
    {
        var root = Path.TrimEndingDirectorySeparator(directory);
        return path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(root + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static void ActivateMsix(string aumid)
    {
        var manager = (IApplicationActivationManager)new ApplicationActivationManager();
        try
        {
            var result = manager.ActivateApplication(aumid, null, ActivateOptions.None, out _);
            if (result < 0)
            {
                throw new InvalidOperationException(
                    $"Windows could not activate the app (HRESULT 0x{result:X8}).");
            }
        }
        finally
        {
            Marshal.FinalReleaseComObject(manager);
        }
    }

    private static void StartSquirrelLauncher(AppDefinition app)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = app.Launch.UpdateExe,
            WorkingDirectory = Path.GetDirectoryName(app.Launch.UpdateExe) ?? string.Empty,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("--processStart");
        startInfo.ArgumentList.Add(app.Launch.ProcessStart);

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("The app launcher did not start.");
    }

    private static void StartExecutable(AppDefinition app)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = app.Launch.Path,
            WorkingDirectory = app.Launch.WorkingDirectory,
            UseShellExecute = false,
        };

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("The app did not start.");
    }

    /// <summary>No shell and no elevation: a program that demands administrator rights fails to start.</summary>
    private static void StartCommand(AppDefinition app)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = app.Launch.Path,
            WorkingDirectory = app.Launch.WorkingDirectory.Length > 0
                ? app.Launch.WorkingDirectory
                : Path.GetDirectoryName(app.Launch.Path) ?? string.Empty,
            UseShellExecute = false,
        };
        foreach (var argument in app.Launch.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("The program did not start.");
    }

    private static void OpenWithExplorer(string folder)
    {
        // Explorer would treat a missing path or a file differently, so only open an existing folder.
        if (!Directory.Exists(folder))
        {
            throw new DirectoryNotFoundException("The folder does not exist.");
        }

        using var process = Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
    }

    private static void OpenUrl(string address)
    {
        var link = ShareService.ParseLink(address) ?? throw new InvalidOperationException("Not a web address.");
        using var process = Process.Start(new ProcessStartInfo { FileName = link.AbsoluteUri, UseShellExecute = true });
    }

    private static string? ResolvePackageInstallLocation(string packageFamilyName)
    {
        try
        {
            uint count = 0;
            uint bufferLength = 0;
            var result = GetPackagesByPackageFamily(
                packageFamilyName,
                ref count,
                IntPtr.Zero,
                ref bufferLength,
                IntPtr.Zero);
            if (count == 0
                || (result != ErrorSuccess && result != ErrorInsufficientBuffer)
                || bufferLength == 0)
            {
                return null;
            }

            var namesBuffer = Marshal.AllocHGlobal(checked((int)count * IntPtr.Size));
            var stringBuffer = Marshal.AllocHGlobal(checked((int)bufferLength * sizeof(char)));
            try
            {
                var actualCount = count;
                var actualBufferLength = bufferLength;
                result = GetPackagesByPackageFamily(
                    packageFamilyName,
                    ref actualCount,
                    namesBuffer,
                    ref actualBufferLength,
                    stringBuffer);
                if (result != ErrorSuccess)
                {
                    return null;
                }

                for (var index = 0; index < Math.Min(actualCount, count); index++)
                {
                    var namePointer = Marshal.ReadIntPtr(namesBuffer, index * IntPtr.Size);
                    var fullName = Marshal.PtrToStringUni(namePointer);
                    if (string.IsNullOrEmpty(fullName))
                    {
                        continue;
                    }

                    var path = GetPackageInstallPath(fullName);
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        return path;
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(namesBuffer);
                Marshal.FreeHGlobal(stringBuffer);
            }
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException or OverflowException)
        {
        }

        return null;
    }

    private static string? GetPackageInstallPath(string packageFullName)
    {
        uint pathLength = 0;
        var result = GetPackagePathByFullName(packageFullName, ref pathLength, IntPtr.Zero);
        if (pathLength == 0 || (result != ErrorSuccess && result != ErrorInsufficientBuffer))
        {
            return null;
        }

        var pathBuffer = Marshal.AllocHGlobal(checked((int)pathLength * sizeof(char)));
        try
        {
            var actualLength = pathLength;
            result = GetPackagePathByFullName(packageFullName, ref actualLength, pathBuffer);
            if (result != ErrorSuccess)
            {
                return null;
            }

            var path = Marshal.PtrToStringUni(pathBuffer);
            return string.IsNullOrWhiteSpace(path)
                ? null
                : Path.TrimEndingDirectorySeparator(path);
        }
        finally
        {
            Marshal.FreeHGlobal(pathBuffer);
        }
    }

    private static IntPtr FindBestMainWindow(HashSet<int> processIds, bool requireVisible)
    {
        var bestWindow = IntPtr.Zero;
        var bestScore = long.MinValue;

        EnumWindows(
            (window, _) =>
            {
                if (!IsMainWindowCandidate(window, processIds, requireVisible))
                {
                    return true;
                }

                var visible = IsWindowVisible(window);
                var area = 0L;
                if (GetWindowRect(window, out var rect))
                {
                    area = Math.Max(0, rect.Right - rect.Left) * (long)Math.Max(0, rect.Bottom - rect.Top);
                }

                // Prefer visible windows, then the largest one (main window over helper windows).
                var score = (visible ? 1_000_000_000_000L : 0L) + area;
                if (bestWindow == IntPtr.Zero || score > bestScore)
                {
                    bestWindow = window;
                    bestScore = score;
                }

                return true;
            },
            IntPtr.Zero);

        return bestWindow;
    }

    private static bool IsMainWindowCandidate(IntPtr window, HashSet<int> processIds, bool requireVisible)
    {
        if (GetWindow(window, GwOwner) != IntPtr.Zero)
        {
            return false;
        }

        if ((GetWindowLong(window, GwlExStyle) & WsExToolWindow) != 0)
        {
            return false;
        }

        if (GetWindowThreadProcessId(window, out var processId) == 0
            || !processIds.Contains((int)processId))
        {
            return false;
        }

        if (requireVisible && !IsWindowVisible(window))
        {
            return false;
        }

        return GetWindowTextLength(window) > 0;
    }

    private const int GwOwner = 4;

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

    [ComImport]
    [Guid("2e941141-7f97-4756-ba1d-9decde894a3d")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig]
        int ActivateApplication(
            [MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [MarshalAs(UnmanagedType.LPWStr)] string? arguments,
            ActivateOptions options,
            out uint processId);
    }

    [ComImport]
    [Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")]
    private class ApplicationActivationManager
    {
    }

    private enum ActivateOptions
    {
        None = 0,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

    [DllImport("user32.dll", EntryPoint = "GetWindowTextLengthW", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr window);

    [DllImport("user32.dll", EntryPoint = "GetWindowThreadProcessId")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll", EntryPoint = "IsWindowVisible")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll", EntryPoint = "IsIconic")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll", EntryPoint = "ShowWindow")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(IntPtr window, int command);

    [DllImport("user32.dll", EntryPoint = "SetForegroundWindow")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll", EntryPoint = "BringWindowToTop")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BringWindowToTop(IntPtr window);

    [DllImport("user32.dll", EntryPoint = "GetWindow")]
    private static extern IntPtr GetWindow(IntPtr window, int command);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", EntryPoint = "GetAncestor")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowRect")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out Rect rect);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", EntryPoint = "GetPackagesByPackageFamily", CharSet = CharSet.Unicode)]
    private static extern int GetPackagesByPackageFamily(
        string packageFamilyName,
        ref uint count,
        IntPtr packageFullNames,
        ref uint bufferLength,
        IntPtr buffer);

    [DllImport("kernel32.dll", EntryPoint = "GetPackagePathByFullName", CharSet = CharSet.Unicode)]
    private static extern int GetPackagePathByFullName(
        string packageFullName,
        ref uint pathLength,
        IntPtr path);
}
