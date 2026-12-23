using Deckhand.Core.Control;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;

namespace Deckhand.App;

/// <summary>Shared helpers: agent calls, texts, dialogs and pickers.</summary>
internal static class Ui
{
    private static readonly ResourceLoader Resources = new();

    public static ControlClient Agent { get; } = new();

    public static MainWindow Window { get; set; } = null!;

    public static string Text(string key, params object?[] args)
    {
        var text = Resources.GetString(key);
        return args.Length == 0 ? text : string.Format(System.Globalization.CultureInfo.CurrentCulture, text, args);
    }

    public static Brush Brush(string key) => (Brush)Application.Current.Resources[key];

    /// <summary>Runs an action against the agent and reports a failure in the window.</summary>
    public static async Task<bool> TryAsync(Func<Task> action)
    {
        try
        {
            await action();
            Window.ShowError(null);
            return true;
        }
        catch (ControlException ex)
        {
            Window.ShowError(ex.ErrorCode switch
            {
                "agent_unreachable" => Text("ErrorAgent"),
                "not_an_app" => Text("ErrorNotAnApp"),
                "not_obs" => Text("ErrorNotObs"),
                "invalid_apps" => ex.Message,
                _ => Text("ErrorGeneric", ex.Message),
            });
            return false;
        }
    }

    public static ContentDialog Dialog(string title, object content, string? primary = null, string? close = null) => new()
    {
        XamlRoot = Window.Content.XamlRoot,
        Title = title,
        Content = content,
        PrimaryButtonText = primary ?? string.Empty,
        CloseButtonText = close ?? Text("Cancel"),
        DefaultButton = primary is null ? ContentDialogButton.Close : ContentDialogButton.Primary,
    };

    /// <summary>Confirms a destructive action: red button, and Cancel is the default.</summary>
    public static async Task<bool> ConfirmAsync(string title, string message, string action)
    {
        var dialog = Dialog(title, new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, action);
        dialog.PrimaryButtonStyle = (Style)Application.Current.Resources["DestructiveButton"];
        dialog.DefaultButton = ContentDialogButton.Close;
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    public static async Task<string?> PickFileAsync(params string[] extensions)
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
        foreach (var extension in extensions)
        {
            picker.FileTypeFilter.Add(extension);
        }

        WinRT.Interop.InitializeWithWindow.Initialize(picker, Window.Handle);
        return (await picker.PickSingleFileAsync())?.Path;
    }

    public static async Task<string?> PickFolderAsync()
    {
        var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, Window.Handle);
        return (await picker.PickSingleFolderAsync())?.Path;
    }

    public static void Copy(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }

    public static async Task<BitmapImage?> ImageAsync(string? base64)
    {
        if (base64 is null)
        {
            return null;
        }

        using var stream = new MemoryStream(Convert.FromBase64String(base64));
        var image = new BitmapImage { DecodePixelWidth = 64 };
        await image.SetSourceAsync(stream.AsRandomAccessStream());
        return image;
    }

    public static string Ago(DateTimeOffset? time)
    {
        if (time is not { } value)
        {
            return Text("Never");
        }

        var age = DateTimeOffset.UtcNow - value;
        return age.TotalMinutes < 2 ? Text("JustNow")
            : age.TotalHours < 1 ? Text("MinutesAgo", (int)age.TotalMinutes)
            : age.TotalDays < 1 ? Text("HoursAgo", (int)age.TotalHours)
            : Text("DaysAgo", (int)age.TotalDays);
    }

    /// <summary>Last use is recorded at most once a minute, so two minutes still counts as online.</summary>
    public static bool IsOnline(DateTimeOffset? lastUsed) =>
        lastUsed is { } value && DateTimeOffset.UtcNow - value < TimeSpan.FromMinutes(2);
}
