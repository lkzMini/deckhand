using System.Collections.ObjectModel;
using Deckhand.Core.Control;
using Deckhand.Core.Obs;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace Deckhand.App.Pages;

public sealed class DeckRow(DeckEntry entry, string defaultName)
{
    public DeckEntry Entry => entry;

    public string DefaultName => defaultName;

    public string Title => entry.Label ?? defaultName;

    public string Note => !entry.Present ? Ui.Text("NotInObs")
        : !entry.InMixer ? Ui.Text("NotInMixer")
        : entry.Label is null ? string.Empty
        : defaultName;

    public Visibility NoteVisibility => Note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public double Opacity => entry.Hidden ? 0.5 : 1;

    public string EyeGlyph => entry.Hidden ? "\uED1A" : "\uE7B3";
}

public sealed partial class DeckPage : Page
{
    private ObservableCollection<DeckRow> _scenes = [];
    private ObservableCollection<DeckRow> _inputs = [];
    private ObservableCollection<DeckRow> _actions = [];
    private ObsConnectionStatus _connection;
    private bool _obsConfigured = true;

    public DeckPage() => InitializeComponent();

    protected override async void OnNavigatedTo(NavigationEventArgs e) => await LoadAsync();

    private Task LoadAsync() => Ui.TryAsync(async () =>
    {
        _obsConfigured = (await Ui.Agent.SendAsync<AppsView>(ControlOps.AppsGet)).ObsConfigured;
        var deck = await Ui.Agent.SendAsync<DeckView>(ControlOps.DeckGet);
        _connection = deck.Connection;
        Scenes.ItemsSource = _scenes = Rows(deck.Scenes, name => name);
        Inputs.ItemsSource = _inputs = Rows(deck.Inputs, name => name);
        Actions.ItemsSource = _actions = Rows(deck.Actions, id => Ui.Text("Action_" + id));

        var problem = !_obsConfigured ? "DeckNoObs"
            : deck.Connection switch
            {
                ObsConnectionStatus.Connected => null,
                ObsConnectionStatus.NotRunning => "DeckClosed",
                ObsConnectionStatus.Unavailable => "DeckUnavailable",
                _ => "DeckPassword",
            };
        Notice.IsOpen = problem is not null;
        if (problem is not null)
        {
            Notice.Message = Ui.Text(problem);
            NoticeButton.Content = Ui.Text(!_obsConfigured ? "LocateObs"
                : problem == "DeckPassword" ? "Fix"
                : "Retry");
        }
    });

    private static ObservableCollection<DeckRow> Rows(IReadOnlyList<DeckEntry> entries, Func<string, string> name) =>
        new(entries.Select(entry => new DeckRow(entry, name(entry.Name))));

    private Task SaveAsync() => Ui.TryAsync(() => Ui.Agent.SendAsync(
        ControlOps.DeckSave,
        new DeckView(
            _connection,
            _scenes.Select(row => row.Entry).ToList(),
            _inputs.Select(row => row.Entry).ToList(),
            _actions.Select(row => row.Entry).ToList())));

    private async Task ReplaceAsync(DeckRow row, DeckEntry entry)
    {
        foreach (var list in new[] { _scenes, _inputs, _actions })
        {
            var index = list.IndexOf(row);
            if (index >= 0)
            {
                list[index] = new DeckRow(entry, row.DefaultName);
            }
        }

        await SaveAsync();
    }

    private async void OnReordered(ListViewBase sender, DragItemsCompletedEventArgs args) => await SaveAsync();

    private async void OnToggle(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is DeckRow row)
        {
            await ReplaceAsync(row, row.Entry with { Hidden = !row.Entry.Hidden });
        }
    }

    private async void OnRename(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is not DeckRow row)
        {
            return;
        }

        var box = new TextBox
        {
            Text = row.Title,
            PlaceholderText = row.DefaultName,
            MaxLength = ObsDeckLayout.MaxLabelLength,
        };
        if (await Ui.Dialog(Ui.Text("RenameTitle", row.DefaultName), box, Ui.Text("Save")).ShowAsync()
            == ContentDialogResult.Primary)
        {
            var label = box.Text.Trim();
            await ReplaceAsync(row, row.Entry with
            {
                Label = label.Length == 0 || label == row.DefaultName ? null : label,
            });
        }
    }

    private async void OnNotice(object sender, RoutedEventArgs e)
    {
        if (!_obsConfigured)
        {
            if (await Ui.PickFileAsync(".exe") is { } path)
            {
                await Ui.TryAsync(() => Ui.Agent.SendAsync(ControlOps.ObsSetPath, new TextArgument(path)));
            }
        }
        else if (_connection is ObsConnectionStatus.PasswordRequired or ObsConnectionStatus.AuthenticationFailed)
        {
            Ui.Window.Navigate("settings");
            return;
        }

        await LoadAsync();
    }

    private async void OnStreamMode(object sender, RoutedEventArgs e)
    {
        StreamModeView? current = null;
        AppsView? apps = null;
        await Ui.TryAsync(async () =>
        {
            current = await Ui.Agent.SendAsync<StreamModeView>(ControlOps.StreamModeGet);
            apps = await Ui.Agent.SendAsync<AppsView>(ControlOps.AppsGet);
        });
        if (current is null || apps is null)
        {
            return;
        }

        var scene = new ComboBox { Header = Ui.Text("StreamScene"), HorizontalAlignment = HorizontalAlignment.Stretch };
        scene.Items.Add(Ui.Text("KeepScene"));
        foreach (var row in _scenes.Where(row => row.Entry.Present))
        {
            scene.Items.Add(row.Entry.Name);
        }

        // A saved scene stays selectable while OBS is closed.
        if (current.Scene is { } saved && !scene.Items.Contains(saved))
        {
            scene.Items.Add(saved);
        }

        scene.SelectedItem = current.Scene ?? (object)scene.Items[0];
        var boxes = apps.Apps
            .Select(app => new CheckBox { Content = app.Name, Tag = app.Id, IsChecked = current.Apps.Contains(app.Id) })
            .ToList();
        var panel = new StackPanel { Spacing = 8, Width = 380 };
        panel.Children.Add(new TextBlock { Text = Ui.Text("StreamHint"), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(scene);
        foreach (var box in boxes)
        {
            panel.Children.Add(box);
        }

        var dialog = Ui.Dialog(Ui.Text("StreamTitle"), new ScrollViewer { Content = panel }, Ui.Text("Save"));
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await Ui.TryAsync(() => Ui.Agent.SendAsync(ControlOps.StreamModeSave, new StreamModeView(
                scene.SelectedIndex == 0 ? null : (string)scene.SelectedItem,
                boxes.Where(box => box.IsChecked == true).Select(box => (string)box.Tag).ToList())));
        }
    }
}
