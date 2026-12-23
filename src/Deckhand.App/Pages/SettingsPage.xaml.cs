using Deckhand.Core.Control;
using Deckhand.Core.Obs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Deckhand.App.Pages;

public sealed partial class SettingsPage : Page
{
    private SettingsView? _settings;
    private bool _loading;

    public SettingsPage() => InitializeComponent();

    protected override async void OnNavigatedTo(NavigationEventArgs e) => await LoadAsync();

    private Task LoadAsync() => Ui.TryAsync(async () =>
    {
        _settings = await Ui.Agent.SendAsync<SettingsView>(ControlOps.SettingsGet);
        _loading = true;
        Startup.IsOn = _settings.StartWithWindows;
        _loading = false;
        ObsState.Text = Ui.Text(_settings.ObsPasswordSaved ? "PasswordSaved" : "PasswordMissing");
        Forget.IsEnabled = _settings.ObsPasswordSaved;
        PortState.Text = Ui.Text("PortState", _settings.Port);
    });

    private async void OnStartup(object sender, RoutedEventArgs e)
    {
        if (!_loading)
        {
            await Ui.TryAsync(() => Ui.Agent.SendAsync(ControlOps.SettingsSetStartup, new FlagArgument(Startup.IsOn)));
            await LoadAsync();
        }
    }

    private async void OnSetPassword(object sender, RoutedEventArgs e)
    {
        var box = new PasswordBox { Width = 380 };
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = Ui.Text("PasswordHelp"), TextWrapping = TextWrapping.Wrap, Width = 380 });
        panel.Children.Add(box);
        if (await Ui.Dialog(Ui.Text("PasswordTitle"), panel, Ui.Text("Save")).ShowAsync() == ContentDialogResult.Primary
            && box.Password.Length > 0)
        {
            await Ui.TryAsync(() => Ui.Agent.SendAsync(ControlOps.ObsSetPassword, new TextArgument(box.Password)));
            await LoadAsync();
            await TestAsync();
        }
    }

    private async void OnForgetPassword(object sender, RoutedEventArgs e)
    {
        await Ui.TryAsync(() => Ui.Agent.SendAsync(ControlOps.ObsClearPassword));
        await LoadAsync();
    }

    private async void OnTest(object sender, RoutedEventArgs e) => await TestAsync();

    private Task TestAsync() => Ui.TryAsync(async () =>
    {
        var deck = await Ui.Agent.SendAsync<DeckView>(ControlOps.DeckGet);
        ObsState.Text = Ui.Text(deck.Connection switch
        {
            ObsConnectionStatus.Connected => "TestOk",
            ObsConnectionStatus.NotRunning => "DeckClosed",
            ObsConnectionStatus.PasswordRequired => "PasswordMissing",
            ObsConnectionStatus.AuthenticationFailed => "TestRejected",
            _ => "DeckUnavailable",
        });
    });

    private async void OnSensorHelp(object sender, RoutedEventArgs e)
    {
        var text = new TextBlock
        {
            Text = Ui.Text("SensorSteps"),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            Width = 420,
        };
        await Ui.Dialog(Ui.Text("SensorTitle/Text"), text, close: Ui.Text("Close")).ShowAsync();
    }

    private async void OnChangePort(object sender, RoutedEventArgs e)
    {
        var box = new NumberBox { Minimum = 1, Maximum = 65535, Value = _settings?.Port ?? 47470 };
        var panel = new StackPanel { Spacing = 10, Width = 380 };
        panel.Children.Add(new TextBlock { Text = Ui.Text("PortHelp"), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(box);
        if (await Ui.Dialog(Ui.Text("PortTitle/Text"), panel, Ui.Text("SaveRestart")).ShowAsync()
            == ContentDialogResult.Primary && box.Value is >= 1 and <= 65535)
        {
            await Ui.TryAsync(async () =>
            {
                await Ui.Agent.SendAsync(ControlOps.SettingsSetPort, new NumberArgument((int)box.Value));
                await Ui.Agent.SendAsync(ControlOps.Restart);
            });
            await Task.Delay(TimeSpan.FromSeconds(3));
            await LoadAsync();
        }
    }

    private void OnGuide(object sender, RoutedEventArgs e) => Ui.Window.Navigate("guide");
}
