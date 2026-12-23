using Deckhand.Core.Control;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Deckhand.App.Pages;

public sealed partial class GuidePage : Page
{
    public GuidePage() => InitializeComponent();

    protected override async void OnNavigatedTo(NavigationEventArgs e) => await Ui.TryAsync(async () =>
    {
        var status = await Ui.Agent.SendAsync<AgentStatus>(ControlOps.Status);
        Mark(PairIcon, status.Devices.Count > 0);
        Mark(ObsIcon, status.ObsConnected);
        Mark(AppsIcon, status.AppCount > 0);
    });

    private static void Mark(FontIcon icon, bool done)
    {
        if (done)
        {
            icon.Glyph = "\uE73E";
            icon.Foreground = Ui.Brush("OkBrush");
        }
    }

    private void OnStep(object sender, RoutedEventArgs e) => Ui.Window.Navigate((string)((Button)sender).Tag);

    private async void OnDone(object sender, RoutedEventArgs e)
    {
        await Ui.TryAsync(() => Ui.Agent.SendAsync(ControlOps.GuideDone));
        Ui.Window.Navigate("status");
    }
}
