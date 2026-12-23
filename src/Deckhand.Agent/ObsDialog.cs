using System.Windows.Forms;
using Deckhand.Core.Obs;

namespace Deckhand.Agent;

/// <summary>
/// Lets the user save the obs-websocket password. A saved password is never shown again.
/// </summary>
internal sealed class ObsDialog : Form
{
    private readonly ObsSettingsStore _settings;
    private readonly ObsService _obs;
    private readonly TextBox _passwordBox;
    private readonly Label _statusLabel;
    private readonly Button _saveButton;
    private readonly Button _removeButton;
    private readonly Button _testButton;

    public ObsDialog(ObsSettingsStore settings, ObsService obs)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _obs = obs ?? throw new ArgumentNullException(nameof(obs));

        DialogLayout.Apply(this, "OBS connection - Deckhand", new Size(560, 330));

        var intro = DialogLayout.Text(
            "Deckhand controls OBS through its WebSocket server on this PC (127.0.0.1:4455). "
            + "In OBS, open Tools > WebSocket Server Settings, enable the server, and copy the password from "
            + "Show Connect Info. It is encrypted for your Windows account and never sent to the phone.");

        _passwordBox = new TextBox
        {
            UseSystemPasswordChar = true,
            Dock = DockStyle.Fill,
            MaxLength = 256,
            AccessibleName = "OBS WebSocket password",
            Margin = new Padding(0, 0, 0, 8),
        };
        _passwordBox.TextChanged += (_, _) => UpdateButtons();

        _statusLabel = DialogLayout.Text(string.Empty);

        _saveButton = DialogLayout.Button("Save password", async (_, _) => await SaveAsync());
        _removeButton = DialogLayout.Button("Remove password", (_, _) => RemovePassword());
        _testButton = DialogLayout.Button("Test connection", async (_, _) => await TestAsync());
        var closeButton = DialogLayout.Button("Close", null);
        closeButton.DialogResult = DialogResult.OK;

        DialogLayout.Build(
            this,
            [intro, DialogLayout.Text("WebSocket password:"), _passwordBox, _statusLabel],
            fillRow: 3,
            [closeButton, _testButton, _removeButton, _saveButton]);
        AcceptButton = _saveButton;
        CancelButton = closeButton;

        _statusLabel.Text = _settings.HasPassword ? "A password is saved." : "No password is saved.";
        UpdateButtons();
    }

    private async Task SaveAsync()
    {
        try
        {
            _settings.SetPassword(_passwordBox.Text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.Security.Cryptography.CryptographicException)
        {
            _statusLabel.Text = "The password could not be saved.";
            return;
        }

        _passwordBox.Clear();
        await TestAsync();
    }

    private void RemovePassword()
    {
        try
        {
            _settings.ClearPassword();
            _statusLabel.Text = "The password was removed.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _statusLabel.Text = "The password could not be removed.";
        }

        UpdateButtons();
    }

    private async Task TestAsync()
    {
        _statusLabel.Text = "Connecting to OBS...";
        _testButton.Enabled = false;
        var snapshot = await _obs.GetSnapshotAsync();
        if (IsDisposed)
        {
            return;
        }

        _statusLabel.Text = snapshot.Status switch
        {
            ObsConnectionStatus.Connected =>
                $"Connected. OBS has {snapshot.State!.Scenes.Count} scenes and "
                + $"{snapshot.State.AudioInputs.Count} audio inputs.",
            ObsConnectionStatus.NotRunning => "OBS is not running. Start it and test again.",
            ObsConnectionStatus.PasswordRequired => "OBS asks for a password, and none is saved.",
            ObsConnectionStatus.AuthenticationFailed => "OBS rejected the saved password.",
            _ => "OBS is running but its WebSocket server did not answer. Check that it is enabled on port 4455.",
        };
        _testButton.Enabled = true;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        _saveButton.Enabled = _passwordBox.TextLength > 0;
        _removeButton.Enabled = _settings.HasPassword;
    }
}

/// <summary>Shared look for the small tray dialogs.</summary>
internal static class DialogLayout
{
    public static void Apply(Form form, string title, Size size)
    {
        form.Text = title;
        form.FormBorderStyle = FormBorderStyle.Sizable;
        form.MinimizeBox = false;
        form.MaximizeBox = false;
        form.ShowInTaskbar = false;
        form.StartPosition = FormStartPosition.CenterScreen;
        form.TopMost = true;
        form.AutoScaleMode = AutoScaleMode.Dpi;
        form.Font = new Font("Segoe UI", 9.5f);
        form.ClientSize = size;
        form.MinimumSize = size;
        form.Padding = new Padding(16);
    }

    public static Label Text(string text) => new()
    {
        Text = text,
        AutoSize = true,
        Dock = DockStyle.Fill,
        Margin = new Padding(0, 0, 0, 8),
    };

    public static Button Button(string text, EventHandler? click)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            MinimumSize = new Size(90, 32),
        };
        button.Click += click;
        return button;
    }

    /// <summary>Stacks rows with right-aligned buttons below; <paramref name="fillRow"/> takes spare height.</summary>
    public static void Build(Form form, Control[] rows, int fillRow, Control[] buttons)
    {
        var buttonPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = true,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 8, 0, 0),
        };
        buttonPanel.Controls.AddRange(buttons);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = rows.Length + 1,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        for (var row = 0; row < rows.Length; row++)
        {
            layout.RowStyles.Add(row == fillRow
                ? new RowStyle(SizeType.Percent, 100f)
                : new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(rows[row], 0, row);
        }

        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(buttonPanel, 0, rows.Length);
        form.Controls.Add(layout);
    }
}
