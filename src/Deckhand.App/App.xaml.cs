using Microsoft.UI.Xaml;

namespace Deckhand.App;

public partial class App : Application
{
    private MainWindow? _window;

    public App() => InitializeComponent();

    /// <summary>Shows the window at a page, also when another start of the app was redirected here.</summary>
    internal void Show(string page)
    {
        _window ??= new MainWindow();
        _window.Show(page);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args) => Show(Program.ReadPage(Environment.CommandLine));
}
