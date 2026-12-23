using Deckhand.App.Pages;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Deckhand.App;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Ui.Window = this;
        Title = "Deckhand";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBar);
        AppWindow.TitleBar.ButtonForegroundColor = Microsoft.UI.Colors.White;
        var scale = GetDpiForWindow(Handle) / 96.0;
        AppWindow.Resize(new((int)(1080 * scale), (int)(760 * scale)));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)(860 * scale);
            presenter.PreferredMinimumHeight = (int)(560 * scale);
        }
    }

    internal nint Handle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    /// <summary>Brings the window forward at a page: status, apps, deck, devices, settings, pair or guide.</summary>
    internal void Show(string page)
    {
        Activate();
        SetForegroundWindow(Handle);
        if (Content is FrameworkElement { IsLoaded: false } root)
        {
            // Dialogs and pages need the window content to be live.
            root.Loaded += (_, _) => Navigate(page);
        }
        else
        {
            Navigate(page);
        }
    }

    internal void Navigate(string page)
    {
        var tag = page switch { "pair" => "devices", "guide" => "status", _ => page };
        var item = Navigation.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(entry => (string)entry.Tag == tag)
            ?? (NavigationViewItem)Navigation.MenuItems[0];
        Navigation.SelectionChanged -= OnSelectionChanged;
        Navigation.SelectedItem = item;
        Navigation.SelectionChanged += OnSelectionChanged;
        Open(page == "guide" ? "guide" : (string)item.Tag, page == "pair");
    }

    internal void ShowError(string? message)
    {
        ErrorBar.Message = message ?? string.Empty;
        ErrorBar.IsOpen = message is not null;
    }

    private void OnSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem item)
        {
            Open((string)item.Tag, false);
        }
    }

    private void Open(string tag, bool pair)
    {
        ShowError(null);
        Pages.Navigate(
            tag switch
            {
                "apps" => typeof(AppsPage),
                "deck" => typeof(DeckPage),
                "devices" => typeof(DevicesPage),
                "settings" => typeof(SettingsPage),
                "guide" => typeof(GuidePage),
                _ => typeof(StatusPage),
            },
            pair);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);
}
