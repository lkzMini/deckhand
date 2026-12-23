using Deckhand.Core.Devices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Deckhand.App.Pages;

public sealed class DeviceRow(DeviceInfo device)
{
    public string Id => device.Id;

    public string Name => device.Name;

    public string Detail => Ui.Text(
        "DeviceDetail",
        device.CreatedAtUtc.LocalDateTime.ToShortDateString(),
        Ui.Ago(device.LastUsedAtUtc));

    public string State => Ui.IsOnline(device.LastUsedAtUtc) ? Ui.Text("Online") : string.Empty;

    public Brush Brush => Ui.Brush(Ui.IsOnline(device.LastUsedAtUtc) ? "OkBrush" : "MutedBrush");
}

public sealed class CheckRow
{
    public required string Glyph { get; init; }

    public required Brush Brush { get; init; }

    public required string Title { get; init; }

    public string Detail { get; init; } = string.Empty;

    public string Command { get; init; } = string.Empty;

    public string ActionLabel { get; init; } = string.Empty;

    public Func<Task>? Action { get; init; }

    public Visibility DetailVisibility => Detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility CommandVisibility => Command.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ActionVisibility => Action is null ? Visibility.Collapsed : Visibility.Visible;
}
