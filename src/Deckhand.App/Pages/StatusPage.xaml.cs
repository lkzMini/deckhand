using Deckhand.Core.Control;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Deckhand.App.Pages;

public sealed partial class StatusPage : Page
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(10) };
    private string _shown = string.Empty;

    public StatusPage()
    {
        InitializeComponent();
        _timer.Tick += async (_, _) => await LoadAsync();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        _timer.Start();
        await LoadAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => _timer.Stop();

    private async Task LoadAsync()
    {
        await Ui.TryAsync(async () =>
        {
            var status = await Ui.Agent.SendAsync<AgentStatus>(ControlOps.Status);
            var settings = await Ui.Agent.SendAsync<SettingsView>(ControlOps.SettingsGet);
            Devices.ItemsSource = status.Devices.Select(device => new DeviceRow(device)).ToList();

            // Rebuild the list only on change, so that selected text and focus are not lost.
            var signature = string.Join('|', status.Checks);
            if (signature != _shown)
            {
                _shown = signature;
                var problems = status.Checks.Count(check => check.Severity >= CheckSeverity.Warning);
                Summary.Text = problems == 0 ? Ui.Text("SummaryOk") : Ui.Text("SummaryProblems", problems);
                Summary.Foreground = Ui.Brush(problems == 0 ? "OkBrush" : "WarningBrush");
                Checks.ItemsSource = status.Checks
                    .OrderByDescending(check => check.Severity)
                    .Select(check => Row(check, settings))
                    .ToList();
            }
        });
        Busy.IsActive = false;
        Busy.Visibility = Visibility.Collapsed;
    }

    private static CheckRow Row(StatusCheck check, SettingsView settings)
    {
        var (glyph, brush) = check.Severity switch
        {
            CheckSeverity.Ok => ("\uE73E", "OkBrush"),
            CheckSeverity.Info => ("\uE946", "MutedBrush"),
            CheckSeverity.Warning => ("\uE7BA", "WarningBrush"),
            _ => ("\uEA39", "DangerBrush"),
        };
        var key = $"Check_{check.Id}_{check.Code}";
        var rule = $"New-NetFirewallRule -DisplayName \"Deckhand Agent\" -Direction Inbound -Action Allow "
            + $"-Program \"{settings.ExecutablePath}\" -Protocol TCP -LocalPort {settings.Port} "
            + "-Profile Private -RemoteAddress LocalSubnet";
        var command = key switch
        {
            "Check_firewall_no_rule" => rule,
            "Check_firewall_blocked" => $"Get-NetFirewallApplicationFilter -Program \"{settings.ExecutablePath}\" "
                + $"| Get-NetFirewallRule | Remove-NetFirewallRule; {rule}",
            "Check_sensor_stopped" => "Start-Service DeckhandSensors",
            _ => string.Empty,
        };
        (string Label, Func<Task>? Action) action = command.Length > 0
            ? (Ui.Text("CopyCommand"), () => { Ui.Copy(command); return Task.CompletedTask; })
            : key switch
            {
                "Check_network_public" => (Ui.Text("OpenNetworkSettings"), async () =>
                    await Windows.System.Launcher.LaunchUriAsync(new Uri("ms-settings:network"))),
                "Check_obs_password_required" or "Check_obs_authentication_failed" or "Check_obs_unavailable" =>
                    (Ui.Text("Fix"), Go("settings")),
                "Check_obs_not_configured" => (Ui.Text("Fix"), Go("deck")),
                "Check_devices_none" => (Ui.Text("PairDevice"), Go("pair")),
                _ => (string.Empty, null),
            };
        return new CheckRow
        {
            Glyph = glyph,
            Brush = Ui.Brush(brush),
            Title = Ui.Text(key + "_Title"),
            Detail = Ui.Text(key + "_Detail", check.Detail ?? string.Empty),
            Command = command,
            ActionLabel = action.Label,
            Action = action.Action,
        };

        static Func<Task> Go(string page) => () =>
        {
            Ui.Window.Navigate(page);
            return Task.CompletedTask;
        };
    }

    private async void OnAction(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is CheckRow { Action: { } action })
        {
            await action();
        }
    }
}
