using Deckhand.Core.Apps;
using Deckhand.Core.Control;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Deckhand.App.Pages;

/// <summary>Name, icon and, depending on the kind, the target of one entry.</summary>
internal static class AppEditor
{
    public static async Task<AppDefinition?> ShowAsync(AppDefinition app)
    {
        var launch = app.Launch;
        var panel = new StackPanel { Spacing = 12, Width = 420 };
        var name = new TextBox { Header = Ui.Text("FieldName"), Text = app.Name, MaxLength = 64 };
        panel.Children.Add(name);

        var icon = app.Icon;
        var preview = new Image { Width = 40, Height = 40 };
        async Task PreviewAsync() => await Ui.TryAsync(async () => preview.Source = await Ui.ImageAsync(
            (await Ui.Agent.SendAsync<IconView>(ControlOps.AppsIcon, app with { Icon = icon })).PngBase64));
        var choose = new Button { Content = Ui.Text("ChooseImage") };
        choose.Click += async (_, _) =>
        {
            if (await Ui.PickFileAsync(".png", ".jpg", ".jpeg", ".bmp", ".ico") is { } path)
            {
                await Ui.TryAsync(async () => icon =
                    (await Ui.Agent.SendAsync<TextArgument>(ControlOps.AppsImportIcon, new TextArgument(path))).Value);
                await PreviewAsync();
            }
        };
        var reset = new Button { Content = Ui.Text("DefaultIcon") };
        reset.Click += async (_, _) =>
        {
            icon = string.Empty;
            await PreviewAsync();
        };
        var icons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        icons.Children.Add(preview);
        icons.Children.Add(choose);
        icons.Children.Add(reset);
        panel.Children.Add(icons);

        TextBox? path = null, arguments = null, url = null;
        ComboBox? closing = null;
        CheckBox? force = null;
        switch (launch.Type)
        {
            case AppLaunchKind.Url:
                panel.Children.Add(url = new TextBox { Header = Ui.Text("FieldAddress"), Text = launch.Url });
                break;
            case AppLaunchKind.Folder:
                panel.Children.Add(path = new TextBox { Header = Ui.Text("FieldFolder"), Text = launch.Path });
                break;
            case AppLaunchKind.Command:
                panel.Children.Add(path = new TextBox { Header = Ui.Text("FieldProgram"), Text = launch.Path });
                panel.Children.Add(arguments = Arguments(launch.Arguments));
                break;
            default:
                if (launch.Type == AppLaunchKind.Executable)
                {
                    // Adding arguments turns a program into a launch-only action.
                    panel.Children.Add(arguments = Arguments([]));
                }

                closing = new ComboBox { Header = Ui.Text("FieldClosing"), HorizontalAlignment = HorizontalAlignment.Stretch };
                closing.Items.Add(Ui.Text("ClosingExits"));
                closing.Items.Add(Ui.Text("ClosingTray"));
                closing.SelectedIndex = app.CloseBehavior == AppCloseBehavior.MinimizeToTray ? 1 : 0;
                panel.Children.Add(closing);
                force = new CheckBox { Content = Ui.Text("AllowForce"), IsChecked = app.AllowForceClose };
                panel.Children.Add(force);
                break;
        }

        await PreviewAsync();
        var dialog = Ui.Dialog(Ui.Text("EditTitle"), new ScrollViewer { Content = panel }, Ui.Text("Save"));
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || name.Text.Trim().Length == 0)
        {
            return null;
        }

        var lines = arguments?.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries) ?? [];
        var type = launch.Type == AppLaunchKind.Executable && lines.Length > 0 ? AppLaunchKind.Command : launch.Type;
        var action = type is AppLaunchKind.Command or AppLaunchKind.Folder or AppLaunchKind.Url;
        return app with
        {
            Name = name.Text.Trim(),
            Icon = icon,
            CloseBehavior = !action && closing?.SelectedIndex == 1
                ? AppCloseBehavior.MinimizeToTray
                : AppCloseBehavior.GracefulExit,
            AllowForceClose = !action && force?.IsChecked == true,
            Launch = launch with
            {
                Type = type,
                Path = path?.Text.Trim() ?? launch.Path,
                Url = url?.Text.Trim() ?? launch.Url,
                Arguments = lines,
            },
        };
    }

    private static TextBox Arguments(IReadOnlyList<string> values) => new()
    {
        Header = Ui.Text("FieldArguments"),
        AcceptsReturn = true,
        Text = string.Join('\r', values),
    };
}
