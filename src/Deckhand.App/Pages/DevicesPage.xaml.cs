using Deckhand.Core.Control;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Deckhand.App.Pages;

public sealed partial class DevicesPage : Page
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _busy;

    public DevicesPage()
    {
        InitializeComponent();
        _timer.Tick += async (_, _) => await RefreshAsync();
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        await LoadDevicesAsync();
        if (e.Parameter is true)
        {
            await StartPairingAsync();
        }

        _timer.Start();
    }

    protected override async void OnNavigatedFrom(NavigationEventArgs e)
    {
        _timer.Stop();
        if (PairingCard.Visibility == Visibility.Visible)
        {
            // Leaving the page takes the code off the screen, so it must stop working.
            await Ui.TryAsync(() => Ui.Agent.SendAsync(ControlOps.PairingCancel));
        }
    }

    private Task LoadDevicesAsync() => Ui.TryAsync(async () =>
    {
        var status = await Ui.Agent.SendAsync<AgentStatus>(ControlOps.Status);
        Devices.ItemsSource = status.Devices.Select(device => new DeviceRow(device)).ToList();
        Empty.Visibility = status.Devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    });

    private async Task RefreshAsync()
    {
        if (_busy || PairingCard.Visibility != Visibility.Visible)
        {
            return;
        }

        _busy = true;
        await Ui.TryAsync(async () =>
        {
            var view = await Ui.Agent.SendAsync<PairingView>(ControlOps.PairingGet);
            Render(view);
            if (view.State == "consumed")
            {
                await LoadDevicesAsync();
            }
        });
        _busy = false;
    }

    private Task StartPairingAsync() => Ui.TryAsync(async () =>
    {
        Render(await Ui.Agent.SendAsync<PairingView>(ControlOps.PairingStart));
        PairingCard.Visibility = Visibility.Visible;
    });

    private void Render(PairingView view)
    {
        var active = view.State == "active";
        PairingHint.Text = Ui.Text(view.State switch
        {
            "consumed" => "PairingDone",
            "expired" => "PairingExpired",
            "invalidated" => "PairingInvalidated",
            _ => "PairingEnter",
        });
        Addresses.Text = view.Addresses.Count > 0
            ? string.Join(Environment.NewLine, view.Addresses.Select(url => new Uri(url).Authority))
            : Ui.Text("NoNetwork");
        Code.Text = active ? view.Code : "----";
        CodeCaption.Text = active
            ? Ui.Text("CodeExpires", view.SecondsRemaining / 60, view.SecondsRemaining % 60)
                + (view.FailedAttempts > 0 ? " · " + Ui.Text("CodeFailures", view.FailedAttempts) : string.Empty)
            : string.Empty;
        Fingerprint.Text = view.Fingerprint;
    }

    private async void OnPair(object sender, RoutedEventArgs e) => await StartPairingAsync();

    private async void OnClosePairing(object sender, RoutedEventArgs e)
    {
        PairingCard.Visibility = Visibility.Collapsed;
        await Ui.TryAsync(() => Ui.Agent.SendAsync(ControlOps.PairingCancel));
    }

    private async void OnRevoke(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is DeviceRow row
            && await Ui.ConfirmAsync(Ui.Text("RevokeTitle", row.Name), Ui.Text("RevokeMessage"), Ui.Text("Revoke/Content")))
        {
            await Ui.TryAsync(() => Ui.Agent.SendAsync(ControlOps.DeviceRevoke, new TextArgument(row.Id)));
            await LoadDevicesAsync();
        }
    }
}
