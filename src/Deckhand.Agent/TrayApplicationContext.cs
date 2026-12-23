using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using Deckhand.Core.Control;
using Deckhand.Core.Power;
using PowerState = Deckhand.Core.Power.PowerState;

namespace Deckhand.Agent;

/// <summary>The notification area icon. Everything else is in the Deckhand window, a separate process.</summary>
internal sealed class TrayApplicationContext : ApplicationContext
{
    private const int StatusIntervalMilliseconds = 30_000;

    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly PowerService _power;
    private readonly ControlService _control;
    private readonly ToolStripMenuItem _cancelPowerItem;
    private readonly Dictionary<CheckSeverity, Icon> _icons;
    private readonly Icon _startingIcon;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = StatusIntervalMilliseconds };
    private CheckSeverity _severity = CheckSeverity.Ok;
    private bool _checking;

    public TrayApplicationContext(PowerService power, ControlService control)
    {
        _power = power;
        _control = control;
        _icons = new()
        {
            [CheckSeverity.Ok] = IconFactory.CreateTrayIcon(TrayColors.Ok, TrayMark.Check),
            [CheckSeverity.Info] = IconFactory.CreateTrayIcon(TrayColors.Ok, TrayMark.Check),
            [CheckSeverity.Warning] = IconFactory.CreateTrayIcon(TrayColors.Warning, TrayMark.Exclamation),
            [CheckSeverity.Error] = IconFactory.CreateTrayIcon(TrayColors.Warning, TrayMark.Cross),
        };
        _startingIcon = IconFactory.CreateTrayIcon(TrayColors.Off, TrayMark.None);

        _menu = new ContextMenuStrip();
        _menu.Items.Add(new ToolStripMenuItem(Strings.Get("MenuOpen"), null, (_, _) => Open("status")));
        _menu.Items.Add(new ToolStripMenuItem(Strings.Get("MenuPair"), null, (_, _) => Open("pair")));
        _cancelPowerItem = new ToolStripMenuItem(string.Empty, null, (_, _) => _power.Cancel()) { Visible = false };
        _menu.Items.Add(_cancelPowerItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(new ToolStripMenuItem(Strings.Get("MenuExit"), null, (_, _) => ExitApplication()));

        _notifyIcon = new NotifyIcon
        {
            Icon = _startingIcon,
            Text = Strings.Get("TrayStarting"),
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _notifyIcon.MouseClick += (_, args) =>
        {
            if (args.Button == MouseButtons.Left)
            {
                Open("status");
            }
        };
        _notifyIcon.BalloonTipClicked += (_, _) => Open("status");

        // Background threads reach this one through the menu handle.
        _ = _menu.Handle;
        _power.Changed += OnPowerChanged;
        _timer.Tick += async (_, _) => await RefreshAsync();
        _timer.Start();
        _ = _menu.BeginInvoke(async () => await RefreshAsync());
    }

    /// <summary>Opens the window at a page. A window that is already open brings itself forward.</summary>
    public static void Open(string page)
    {
        var executable = Path.Combine(AppContext.BaseDirectory, "app", "Deckhand.App.exe");
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = executable,
                ArgumentList = { "--page", page },
                UseShellExecute = false,
            });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            MessageBox.Show(
                string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.Get("WindowMissing"), executable),
                "Deckhand",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    public void InvokeOnUi(Action action) => _menu.BeginInvoke(action);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _power.Changed -= OnPowerChanged;
            _timer.Dispose();
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
            _menu.Dispose();
            _startingIcon.Dispose();
            foreach (var icon in _icons.Values)
            {
                icon.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    private async Task RefreshAsync()
    {
        if (_checking)
        {
            return;
        }

        _checking = true;
        try
        {
            var status = await Task.Run(() => _control.GetStatusAsync());
            var text = Strings.Get(status.Overall switch
            {
                CheckSeverity.Error => "TrayError",
                CheckSeverity.Warning => "TrayWarning",
                _ => "TrayOk",
            });
            _notifyIcon.Icon = _icons[status.Overall];
            _notifyIcon.Text = text;
            if (status.Overall > _severity && status.Overall >= CheckSeverity.Warning)
            {
                _notifyIcon.ShowBalloonTip(10_000, "Deckhand", text, ToolTipIcon.Warning);
            }

            _severity = status.Overall;
        }
        catch (Exception)
        {
            _notifyIcon.Icon = _icons[CheckSeverity.Error];
            _notifyIcon.Text = Strings.Get("TrayError");
        }
        finally
        {
            _checking = false;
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
        var restart = state.Pending?.Action == PowerAction.Restart;
        var pending = restart || state.Pending?.Action == PowerAction.ShutDown;
        _cancelPowerItem.Visible = pending;
        if (!pending)
        {
            return;
        }

        _cancelPowerItem.Text = Strings.Get(restart ? "MenuCancelRestart" : "MenuCancelShutdown");
        _notifyIcon.ShowBalloonTip(
            10_000,
            "Deckhand",
            string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                Strings.Get(restart ? "BalloonRestart" : "BalloonShutdown"),
                (int)PowerService.CancelWindow.TotalSeconds),
            ToolTipIcon.Warning);
    }

    private void ExitApplication()
    {
        _notifyIcon.Visible = false;
        ExitThread();
    }
}

/// <summary>Draws the Deckhand mark (four tiles) with a state dot.</summary>
internal static class IconFactory
{
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public static Icon CreateTrayIcon(Color state, TrayMark mark)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(Color.Transparent);
            using var tile = new SolidBrush(Color.FromArgb(91, 140, 255));
            foreach (var (x, y) in new[] { (1, 1), (17, 1), (1, 17), (17, 17) })
            {
                graphics.FillRectangle(tile, x, y, 13, 13);
            }

            using var ring = new SolidBrush(Color.FromArgb(15, 17, 21));
            using var dot = new SolidBrush(state);
            graphics.FillEllipse(ring, 14, 14, 18, 18);
            graphics.FillEllipse(dot, 16, 16, 14, 14);

            using var pen = new Pen(Color.FromArgb(15, 17, 21), 2.5f);
            switch (mark)
            {
                case TrayMark.Check:
                    graphics.DrawLines(pen, [new Point(19, 23), new Point(22, 26), new Point(27, 20)]);
                    break;
                case TrayMark.Exclamation:
                    graphics.DrawLine(pen, 23, 18, 23, 24);
                    graphics.DrawLine(pen, 23, 26, 23, 28);
                    break;
                case TrayMark.Cross:
                    graphics.DrawLine(pen, 20, 20, 26, 26);
                    graphics.DrawLine(pen, 26, 20, 20, 26);
                    break;
            }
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

/// <summary>The same meanings as the window: green OK, amber needs attention, gray not ready.</summary>
internal static class TrayColors
{
    public static readonly Color Ok = Color.FromArgb(62, 207, 142);
    public static readonly Color Warning = Color.FromArgb(245, 185, 66);
    public static readonly Color Off = Color.FromArgb(152, 161, 178);
}

internal enum TrayMark
{
    None,
    Check,
    Exclamation,
    Cross,
}
