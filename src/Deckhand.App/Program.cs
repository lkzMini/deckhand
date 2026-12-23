using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;

namespace Deckhand.App;

/// <summary>One window per user: a second start hands its request to the first one and exits.</summary>
internal static class Program
{
    private static DispatcherQueue? _dispatcher;

    [STAThread]
    private static void Main()
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        var instance = AppInstance.FindOrRegisterForKey("Deckhand.Window");
        if (!instance.IsCurrent)
        {
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            AllowSetForegroundWindow(instance.ProcessId);
            Task.Run(() => instance.RedirectActivationToAsync(activation).AsTask()).Wait();
            return;
        }

        instance.Activated += (_, arguments) =>
        {
            var page = arguments.Data is ILaunchActivatedEventArgs launch ? ReadPage(launch.Arguments) : "status";
            _dispatcher?.TryEnqueue(() => ((App)Application.Current).Show(page));
        };
        Application.Start(parameters =>
        {
            _dispatcher = DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(_dispatcher));
            _ = new App();
        });
    }

    internal static string ReadPage(string commandLine)
    {
        var parts = commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var index = Array.IndexOf(parts, "--page");
        return index >= 0 && index + 1 < parts.Length ? parts[index + 1].Trim('"') : "status";
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
