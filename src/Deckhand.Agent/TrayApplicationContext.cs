using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Windows.Forms;
using Deckhand.Core.Apps;
using Deckhand.Core.Devices;
using Deckhand.Core.Obs;
using Deckhand.Core.Pairing;
using Deckhand.Core.Power;
using Deckhand.Core.StreamMode;
using PowerState = Deckhand.Core.Power.PowerState;

namespace Deckhand.Agent;

internal sealed class TrayApplicationContext : ApplicationContext
{
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _icon;
    private readonly ContextMenuStrip _menu;
    private readonly int _port;
    private readonly X509Certificate2 _certificate;
    private readonly DeviceStore _devices;
    private readonly PairingService _pairing;
    private readonly ObsSettingsStore _obsSettings;
    private readonly ObsService _obs;
    private readonly AppManager _apps;
    private readonly StreamModeStore _streamMode;
    private readonly PowerService _power;
    private readonly ToolStripMenuItem _cancelPowerItem;
    private readonly ToolStripMenuItem _startupItem;

    public TrayApplicationContext(
        int port,
        X509Certificate2 certificate,
        DeviceStore devices,
        PairingService pairing,
        ObsSettingsStore obsSettings,
        ObsService obs,
        AppManager apps,
        StreamModeStore streamMode,
        PowerService power)
    {
        _port = port;
        _certificate = certificate;
        _devices = devices;
        _pairing = pairing;
        _obsSettings = obsSettings;
        _obs = obs;
        _apps = apps;
        _streamMode = streamMode;
        _power = power;

        _menu = new ContextMenuStrip();
        var header = new ToolStripMenuItem($"Deckhand - listening on port {port}")
        {
            Enabled = false,
        };
        _menu.Items.Add(header);
        _cancelPowerItem = new ToolStripMenuItem(string.Empty, null, (_, _) => _power.Cancel()) { Visible = false };
        _menu.Items.Add(_cancelPowerItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(new ToolStripMenuItem("Pair a device...", null, (_, _) => ShowPairingDialog()));
        _menu.Items.Add(new ToolStripMenuItem("Devices...", null, (_, _) => ShowDevicesDialog()));
        _menu.Items.Add(new ToolStripMenuItem("OBS connection...", null, (_, _) => ShowObsDialog()));
        _menu.Items.Add(new ToolStripMenuItem("Stream mode...", null, (_, _) => ShowStreamModeDialog()));
        _menu.Items.Add(new ToolStripSeparator());
        _startupItem = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleStartup());
        _menu.Items.Add(_startupItem);
        _menu.Opening += (_, _) => _startupItem.Checked = StartupRegistration.IsEnabled();
        _menu.Items.Add(new ToolStripMenuItem("Exit", null, (_, _) => ExitApplication()));

        _icon = IconFactory.CreateTrayIcon();
        _notifyIcon = new NotifyIcon
        {
            Icon = _icon,
            Text = $"Deckhand - port {port}",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _notifyIcon.DoubleClick += (_, _) => ShowPairingDialog();

        // Power changes arrive on background threads; the handle lets them reach this one.
        _ = _menu.Handle;
        _power.Changed += OnPowerChanged;
    }

    private void ShowPairingDialog()
    {
        using var dialog = new PairingDialog(_port, _certificate, _pairing);
        dialog.ShowDialog();
    }

    private void ShowDevicesDialog()
    {
        using var dialog = new DevicesDialog(_devices);
        dialog.ShowDialog();
    }

    private void ShowObsDialog()
    {
        using var dialog = new ObsDialog(_obsSettings, _obs);
        dialog.ShowDialog();
    }

    private void ShowStreamModeDialog()
    {
        using var dialog = new StreamModeDialog(_streamMode, _apps, _obs);
        dialog.ShowDialog();
    }

    private void ToggleStartup()
    {
        try
        {
            StartupRegistration.SetEnabled(!StartupRegistration.IsEnabled());
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            MessageBox.Show(
                "Windows did not allow changing the startup setting.",
                "Deckhand",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void OnPowerChanged(PowerState state)
    {
        try
        {
            _menu.BeginInvoke(() => ShowPowerState(state));
        }
        catch (InvalidOperationException)
        {
            // The tray is closing.
        }
    }

    private void ShowPowerState(PowerState state)
    {
        var name = state.Pending?.Action switch
        {
            PowerAction.Restart => "restart",
            PowerAction.ShutDown => "shutdown",
            _ => null,
        };
        _cancelPowerItem.Visible = name is not null;
        if (name is null)
        {
            return;
        }

        _cancelPowerItem.Text = $"Cancel {name}";
        _notifyIcon.ShowBalloonTip(
            10_000,
            "Deckhand",
            $"A phone asked for a {name}. It starts in {PowerService.CancelWindow.TotalSeconds:0} seconds. "
                + "To stop it, right-click the Deckhand icon and choose Cancel.",
            ToolTipIcon.Warning);
    }

    private void ExitApplication()
    {
        _notifyIcon.Visible = false;
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _power.Changed -= OnPowerChanged;
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _icon.Dispose();
            _menu.Dispose();
        }

        base.Dispose(disposing);
    }
}

internal static class IconFactory
{
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static Icon CreateTrayIcon()
    {
        using var bitmap = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            graphics.Clear(Color.Transparent);

            using var background = new SolidBrush(Color.FromArgb(15, 92, 130));
            graphics.FillEllipse(background, 1, 1, 30, 30);

            using var font = new Font("Segoe UI", 18f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var format = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
            };
            graphics.DrawString("D", font, Brushes.White, new RectangleF(0, 0, 32, 32), format);
        }

        var handle = bitmap.GetHicon();
        try
        {
            using var temporary = Icon.FromHandle(handle);
            return (Icon)temporary.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }
}
