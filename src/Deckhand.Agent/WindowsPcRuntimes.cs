using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Deckhand.Core.Audio;
using Deckhand.Core.Power;
using Deckhand.Core.Share;
using Deckhand.Core.Winget;
using Microsoft.Win32;

namespace Deckhand.Agent;

internal sealed class WindowsPowerRuntime : IPowerRuntime
{
    public void Execute(PowerAction action)
    {
        switch (action)
        {
            case PowerAction.Lock:
                if (!LockWorkStation())
                {
                    throw new Win32Exception();
                }

                break;
            case PowerAction.Sleep:
                if (!Application.SetSuspendState(System.Windows.Forms.PowerState.Suspend, force: false, disableWakeEvent: false))
                {
                    throw new InvalidOperationException("Windows refused to sleep.");
                }

                break;
            case PowerAction.Restart:
                RunShutdown("/r");
                break;
            case PowerAction.ShutDown:
                RunShutdown("/s");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action));
        }
    }

    /// <summary>
    /// A zero timeout does not imply /f, so an app with unsaved work can still hold the shutdown.
    /// </summary>
    private static void RunShutdown(string mode)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"))
        {
            CreateNoWindow = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add(mode);
        start.ArgumentList.Add("/t");
        start.ArgumentList.Add("0");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("shutdown.exe did not start.");
        if (process.WaitForExit(TimeSpan.FromSeconds(5)) && process.ExitCode != 0)
        {
            throw new InvalidOperationException($"shutdown.exe returned {process.ExitCode}.");
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();
}

internal sealed class WindowsShareRuntime : IShareRuntime
{
    /// <summary>Only called with validated http(s) links, so the shell starts the default browser.</summary>
    public void OpenInBrowser(Uri link)
    {
        using var process = Process.Start(new ProcessStartInfo(link.AbsoluteUri) { UseShellExecute = true });
    }

    /// <summary>The clipboard needs an STA thread, and other programs may hold it for a moment.</summary>
    public void SetClipboardText(string text)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                Clipboard.SetDataObject(text, copy: true, retryTimes: 10, retryDelay: 100);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        })
        {
            IsBackground = true,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(5)))
        {
            throw new TimeoutException("The clipboard did not respond.");
        }

        if (failure is not null)
        {
            throw new InvalidOperationException("The clipboard could not be set.", failure);
        }
    }
}

internal sealed class WindowsWingetRunner : IWingetRunner
{
    public async Task<WingetRunResult> RunAsync(IReadOnlyList<string> arguments)
    {
        // The full path avoids starting another winget.exe found through PATH.
        var executable = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"Microsoft\WindowsApps\winget.exe");
        var start = new ProcessStartInfo(executable)
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("winget did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();

        // Waits for winget itself: a program that an installer leaves running can keep the pipes open.
        await WaitForExitOnlyAsync(process).ConfigureAwait(false);
        await Task.WhenAny(Task.WhenAll(output, error), Task.Delay(TimeSpan.FromSeconds(5))).ConfigureAwait(false);
        return new WingetRunResult(process.ExitCode, output.IsCompletedSuccessfully ? output.Result : string.Empty);
    }

    private static Task WaitForExitOnlyAsync(Process process)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => completion.TrySetResult();
        if (process.HasExited)
        {
            completion.TrySetResult();
        }

        return completion.Task;
    }
}

/// <summary>Optional start with Windows, for the current user only. Off unless the user turns it on.</summary>
internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Deckhand";

    private static string Command => $"\"{Environment.ProcessPath}\"";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return string.Equals(key?.GetValue(ValueName) as string, Command, StringComparison.OrdinalIgnoreCase);
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
        {
            key.SetValue(ValueName, Command);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }
}

/// <summary>Default audio devices through Windows Core Audio, and media keys.</summary>
internal sealed class WindowsAudioRuntime : IAudioRuntime
{
    private const int DeviceNotFound = unchecked((int)0x80070490);

    public AudioState GetState()
    {
        OutputVolume? output = null;
        TryUse(DataFlow.Render, Role.Multimedia, endpoint =>
        {
            endpoint.GetMasterVolumeLevelScalar(out var level);
            endpoint.GetMute(out var muted);
            output = new OutputVolume((int)Math.Round(level * 100), muted);
        });

        // Calls may use a different default microphone than recordings; muted means all of them are.
        bool? microphoneMuted = null;
        foreach (var role in MicrophoneRoles)
        {
            TryUse(DataFlow.Capture, role, endpoint =>
            {
                endpoint.GetMute(out var muted);
                microphoneMuted = (microphoneMuted ?? true) && muted;
            });
        }

        return new AudioState(output, microphoneMuted);
    }

    public void SetVolume(int percent)
    {
        var level = Math.Clamp(percent, 0, 100) / 100f;
        Use(DataFlow.Render, Role.Multimedia, endpoint => endpoint.SetMasterVolumeLevelScalar(level, Guid.Empty));
    }

    public void SetOutputMuted(bool muted) =>
        Use(DataFlow.Render, Role.Multimedia, endpoint => endpoint.SetMute(muted, Guid.Empty));

    public void SetMicrophoneMuted(bool muted)
    {
        var found = false;
        foreach (var role in MicrophoneRoles)
        {
            found |= TryUse(DataFlow.Capture, role, endpoint => endpoint.SetMute(muted, Guid.Empty));
        }

        if (!found)
        {
            throw new AudioDeviceMissingException();
        }
    }

    public void PressMediaKey(MediaKey key)
    {
        const uint KeyUp = 0x0002;
        const uint ExtendedKey = 0x0001;
        byte virtualKey = key switch
        {
            MediaKey.Next => 0xB0,
            MediaKey.Previous => 0xB1,
            MediaKey.Stop => 0xB2,
            _ => 0xB3,
        };
        keybd_event(virtualKey, 0, ExtendedKey, UIntPtr.Zero);
        keybd_event(virtualKey, 0, ExtendedKey | KeyUp, UIntPtr.Zero);
    }

    private static readonly Role[] MicrophoneRoles = [Role.Console, Role.Communications];

    private static void Use(DataFlow flow, Role role, Action<IAudioEndpointVolume> action)
    {
        if (!TryUse(flow, role, action))
        {
            throw new AudioDeviceMissingException();
        }
    }

    /// <summary>Returns false when there is no default device. The device is looked up every time.</summary>
    private static bool TryUse(DataFlow flow, Role role, Action<IAudioEndpointVolume> action)
    {
        object? enumerator = null;
        IMMDevice? device = null;
        object? endpoint = null;
        try
        {
            enumerator = new MMDeviceEnumerator();
            var result = ((IMMDeviceEnumerator)enumerator).GetDefaultAudioEndpoint(flow, role, out device);
            if (result == DeviceNotFound)
            {
                return false;
            }

            Marshal.ThrowExceptionForHR(result);
            const int InProcessServer = 1;
            device!.Activate(typeof(IAudioEndpointVolume).GUID, InProcessServer, IntPtr.Zero, out endpoint);
            action((IAudioEndpointVolume)endpoint);
            return true;
        }
        finally
        {
            Release(endpoint);
            Release(device);
            Release(enumerator);
        }
    }

    private static void Release(object? value)
    {
        if (value is not null)
        {
            Marshal.ReleaseComObject(value);
        }
    }

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte virtualKey, byte scanCode, uint flags, UIntPtr extraInfo);

    private enum DataFlow
    {
        Render,
        Capture,
    }

    private enum Role
    {
        Console,
        Multimedia,
        Communications,
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator;

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(DataFlow flow, uint stateMask, out IntPtr devices);

        [PreserveSig]
        int GetDefaultAudioEndpoint(DataFlow flow, Role role, out IMMDevice? device);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        void Activate(
            in Guid interfaceId,
            int context,
            IntPtr parameters,
            [MarshalAs(UnmanagedType.IUnknown)] out object instance);
    }

    // The unused methods keep the vtable order.
    [ComImport]
    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(IntPtr notify);

        void UnregisterControlChangeNotify(IntPtr notify);

        void GetChannelCount(out uint count);

        void SetMasterVolumeLevel(float decibels, in Guid context);

        void SetMasterVolumeLevelScalar(float level, in Guid context);

        void GetMasterVolumeLevel(out float decibels);

        void GetMasterVolumeLevelScalar(out float level);

        void SetChannelVolumeLevel(uint channel, float decibels, in Guid context);

        void SetChannelVolumeLevelScalar(uint channel, float level, in Guid context);

        void GetChannelVolumeLevel(uint channel, out float decibels);

        void GetChannelVolumeLevelScalar(uint channel, out float level);

        void SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, in Guid context);

        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}
