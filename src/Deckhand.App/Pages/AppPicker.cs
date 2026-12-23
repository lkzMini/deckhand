using Deckhand.Core.Apps;
using Deckhand.Core.Control;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Deckhand.App.Pages;

/// <summary>Installed apps with a tick box each. Nothing is ticked beforehand.</summary>
internal static class AppPicker
{
    public static async Task<IReadOnlyList<AppDefinition>> ShowAsync(
        IReadOnlyList<InstalledApp> found,
        IReadOnlyList<AppDefinition> existing)
    {
        var names = existing.Select(app => app.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        var boxes = found
            .Where(app => !names.Contains(app.Name))
            .Select(app => new CheckBox { Content = app.Name, Tag = app.Definition })
            .ToList();

        var search = new TextBox { PlaceholderText = Ui.Text("SearchApps", boxes.Count) };
        var list = new StackPanel();
        foreach (var box in boxes)
        {
            list.Children.Add(box);
        }

        search.TextChanged += (_, _) =>
        {
            foreach (var box in boxes)
            {
                box.Visibility = ((string)box.Content).Contains(search.Text, StringComparison.CurrentCultureIgnoreCase)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        };
        var panel = new StackPanel { Spacing = 10, Width = 420 };
        panel.Children.Add(new TextBlock { Text = Ui.Text("PickerHint"), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(search);
        panel.Children.Add(new ScrollViewer { Content = list, Height = 360 });
        var dialog = Ui.Dialog(Ui.Text("PickerTitle"), panel, Ui.Text("AddSelected"));
        return await dialog.ShowAsync() == ContentDialogResult.Primary
            ? boxes.Where(box => box.IsChecked == true).Select(box => (AppDefinition)box.Tag).ToList()
            : [];
    }
}
