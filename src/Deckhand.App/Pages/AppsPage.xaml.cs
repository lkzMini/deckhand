using System.Collections.ObjectModel;
using System.ComponentModel;
using Deckhand.Core.Apps;
using Deckhand.Core.Control;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;

namespace Deckhand.App.Pages;

public sealed class AppRow(AppDefinition definition) : INotifyPropertyChanged
{
    private ImageSource? _icon;

    public event PropertyChangedEventHandler? PropertyChanged;

    public AppDefinition Definition => definition;

    public string Name => definition.Name;

    public string Detail => definition.Launch.Type switch
    {
        AppLaunchKind.Msix => Ui.Text("KindStore"),
        AppLaunchKind.Folder => Ui.Text("KindFolder", definition.Launch.Path),
        AppLaunchKind.Url => Ui.Text("KindLink", definition.Launch.Url),
        AppLaunchKind.Command => Ui.Text(
            "KindCommand",
            $"{System.IO.Path.GetFileName(definition.Launch.Path)} {string.Join(' ', definition.Launch.Arguments)}"),
        _ => Ui.Text("KindInstalled"),
    };

    /// <summary>Shown behind the image, so it is visible only when there is none.</summary>
    public string Glyph => Icon is not null ? string.Empty : definition.Launch.Type switch
    {
        AppLaunchKind.Folder => "\uE8B7",
        AppLaunchKind.Url => "\uE71B",
        _ => "\uE71D",
    };

    public ImageSource? Icon
    {
        get => _icon;
        set
        {
            _icon = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
        }
    }
}

public sealed partial class AppsPage : Page
{
    private ObservableCollection<AppRow> _rows = [];

    public AppsPage() => InitializeComponent();

    protected override async void OnNavigatedTo(NavigationEventArgs e) => await Ui.TryAsync(async () =>
        await ShowAsync((await Ui.Agent.SendAsync<AppsView>(ControlOps.AppsGet)).Apps));

    private async Task ShowAsync(IReadOnlyList<AppDefinition> apps)
    {
        _rows = new ObservableCollection<AppRow>(apps.Select(app => new AppRow(app)));
        List.ItemsSource = _rows;
        Empty.Visibility = apps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var row in _rows.ToList())
        {
            var icon = await Ui.Agent.SendAsync<IconView>(ControlOps.AppsIcon, row.Definition);
            row.Icon = await Ui.ImageAsync(icon.PngBase64);
        }
    }

    /// <summary>Every change is saved at once; devices see it the next time they read the list.</summary>
    private async Task SaveAsync(IReadOnlyList<AppDefinition> apps)
    {
        var saved = await Ui.TryAsync(async () =>
            await ShowAsync((await Ui.Agent.SendAsync<AppsView>(ControlOps.AppsSave, new AppsView(apps, false))).Apps));
        if (!saved)
        {
            await Ui.TryAsync(async () =>
            {
                var current = await Ui.Agent.SendAsync<AppsView>(ControlOps.AppsGet);
                _rows = new ObservableCollection<AppRow>(current.Apps.Select(app => new AppRow(app)));
                List.ItemsSource = _rows;
            });
        }
    }

    private List<AppDefinition> Current() => _rows.Select(row => row.Definition).ToList();

    private async void OnReordered(ListViewBase sender, DragItemsCompletedEventArgs args) => await SaveAsync(Current());

    private async void OnRemove(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is AppRow row)
        {
            await SaveAsync(Current().Where(app => app.Id != row.Definition.Id).ToList());
        }
    }

    private async void OnEdit(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is AppRow row && await AppEditor.ShowAsync(row.Definition) is { } edited)
        {
            await SaveAsync(Current().Select(app => app.Id == edited.Id ? edited : app).ToList());
        }
    }

    private async void OnChoose(object sender, RoutedEventArgs e)
    {
        Busy.Visibility = Visibility.Visible;
        ScanResult? scan = null;
        await Ui.TryAsync(async () => scan = await Ui.Agent.SendAsync<ScanResult>(ControlOps.AppsScan));
        Busy.Visibility = Visibility.Collapsed;
        if (scan is null)
        {
            return;
        }

        var added = await AppPicker.ShowAsync(scan.Apps, Current());
        if (added.Count > 0)
        {
            await AddAsync(added);
        }
    }

    private async Task AddAsync(IReadOnlyList<AppDefinition> added)
    {
        var apps = Current();
        foreach (var app in added)
        {
            apps.Add(app with { Id = AppCatalog.CreateId(app.Name, apps.Select(entry => entry.Id)) });
        }

        await SaveAsync(apps);
    }

    private async Task AddEditedAsync(AppDefinition start)
    {
        if (await AppEditor.ShowAsync(start) is { } edited)
        {
            await AddAsync([edited]);
        }
    }

    private async void OnAddProgram(object sender, RoutedEventArgs e)
    {
        if (await Ui.PickFileAsync(".exe", ".lnk") is not { } path)
        {
            return;
        }

        InstalledApp? found = null;
        await Ui.TryAsync(async () =>
            found = await Ui.Agent.SendAsync<InstalledApp>(ControlOps.AppsResolve, new TextArgument(path)));
        if (found is not null)
        {
            await AddEditedAsync(found.Definition);
        }
    }

    private async void OnAddFolder(object sender, RoutedEventArgs e)
    {
        if (await Ui.PickFolderAsync() is { } path)
        {
            await AddEditedAsync(new AppDefinition
            {
                Name = System.IO.Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } name ? name : path,
                Launch = new AppLaunchDefinition { Type = AppLaunchKind.Folder, Path = path },
            });
        }
    }

    private async void OnAddLink(object sender, RoutedEventArgs e) => await AddEditedAsync(new AppDefinition
    {
        Launch = new AppLaunchDefinition { Type = AppLaunchKind.Url, Url = "https://" },
    });
}
