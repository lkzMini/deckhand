using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Windows.Forms;
using Deckhand.Core.Certificates;
using Deckhand.Core.Network;
using Deckhand.Core.Pairing;

namespace Deckhand.Agent;

internal sealed class PairingDialog : Form
{
    private const string InactiveCode = "- - - -";

    private readonly int _port;
    private readonly PairingService _pairing;
    private readonly System.Windows.Forms.Timer _timer;

    private readonly Label _titleLabel;
    private readonly Label _instructionsLabel;
    private readonly Label _addressesLabel;
    private readonly Label _codeCaptionLabel;
    private readonly Label _codeLabel;
    private readonly Button _copyCodeButton;
    private readonly Label _statusLabel;
    private readonly Label _attemptsLabel;
    private readonly Label _fingerprintCaptionLabel;
    private readonly TextBox _fingerprintBox;
    private readonly Button _copyFingerprintButton;
    private readonly Label _copyNoticeLabel;
    private readonly Button _newCodeButton;
    private readonly Button _closeButton;

    private readonly string _fingerprintColon;
    private string _displayCode = string.Empty;
    private DateTimeOffset _copyNoticeUntilUtc;

    public PairingDialog(int port, X509Certificate2 certificate, PairingService pairing)
    {
        _port = port;
        _pairing = pairing ?? throw new ArgumentNullException(nameof(pairing));

        var fingerprintHex = Fingerprint.ComputeSha256Hex(certificate);
        _fingerprintColon = Fingerprint.FormatColon(fingerprintHex);

        Text = "Pair a device - Deckhand";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.5f);
        ClientSize = new Size(760, 500);
        Padding = new Padding(20);

        _titleLabel = new Label
        {
            Text = "Pair a device",
            Font = new Font("Segoe UI", 15f, FontStyle.Bold),
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 8),
        };

        _instructionsLabel = new Label
        {
            Text = "On your phone, open Deckhand, connect to one of these addresses, and enter the one-time pairing code. "
                + "The phone app shows the certificate fingerprint it received; compare it with the fingerprint below before confirming.",
            AutoSize = true,
            MaximumSize = new Size(700, 0),
            Margin = new Padding(0, 0, 0, 8),
        };

        _addressesLabel = new Label
        {
            Text = BuildAddressText(port),
            Font = new Font("Consolas", 9.5f),
            AutoSize = true,
            UseMnemonic = false,
            Margin = new Padding(0, 0, 0, 14),
        };

        _codeCaptionLabel = new Label
        {
            Text = "One-time pairing code (single use, expires after 2 minutes)",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 0, 0, 2),
        };

        _codeLabel = new Label
        {
            Text = InactiveCode,
            Font = new Font("Consolas", 30f, FontStyle.Bold),
            AutoSize = true,
            Margin = new Padding(0, 0, 20, 0),
        };

        _copyCodeButton = new Button
        {
            Text = "Copy code",
            AutoSize = true,
            MinimumSize = new Size(110, 32),
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 12, 0, 0),
        };
        _copyCodeButton.Click += (_, _) => CopyText(_displayCode, "Pairing code");

        var codePanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 2),
        };
        codePanel.Controls.Add(_codeLabel);
        codePanel.Controls.Add(_copyCodeButton);

        _statusLabel = new Label
        {
            Text = string.Empty,
            Font = new Font("Segoe UI", 10f, FontStyle.Bold),
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 2),
        };

        _attemptsLabel = new Label
        {
            Text = string.Empty,
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 0, 0, 12),
        };

        var statusPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
        };
        statusPanel.Controls.Add(_statusLabel);
        statusPanel.Controls.Add(_attemptsLabel);

        _fingerprintCaptionLabel = new Label
        {
            Text = "SHA-256 certificate fingerprint (compare it with the phone app):",
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 4),
        };

        _fingerprintBox = new TextBox
        {
            Text = Fingerprint.FormatMultiline(fingerprintHex),
            Multiline = true,
            ReadOnly = true,
            WordWrap = false,
            ScrollBars = ScrollBars.None,
            BackColor = SystemColors.Control,
            ForeColor = SystemColors.ControlText,
            Font = new Font("Consolas", 10.5f, FontStyle.Bold),
            BorderStyle = BorderStyle.FixedSingle,
            TabStop = false,
            Height = 72,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 4),
        };

        _copyFingerprintButton = new Button
        {
            Text = "Copy fingerprint",
            AutoSize = true,
            MinimumSize = new Size(130, 28),
            Margin = new Padding(0, 0, 12, 0),
        };
        _copyFingerprintButton.Click += (_, _) => CopyText(_fingerprintColon, "Fingerprint");

        _copyNoticeLabel = new Label
        {
            Text = string.Empty,
            AutoSize = true,
            ForeColor = Color.DarkGreen,
            Visible = false,
            Margin = new Padding(0, 6, 0, 0),
        };

        var copyPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 12),
        };
        copyPanel.Controls.Add(_copyFingerprintButton);
        copyPanel.Controls.Add(_copyNoticeLabel);

        _newCodeButton = new Button
        {
            Text = "New code",
            AutoSize = true,
            MinimumSize = new Size(110, 32),
        };
        _newCodeButton.Click += (_, _) =>
        {
            _pairing.GenerateCode();
            UpdateState();
        };

        _closeButton = new Button
        {
            Text = "Close",
            AutoSize = true,
            MinimumSize = new Size(90, 32),
            DialogResult = DialogResult.OK,
        };

        var buttonPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
        };
        buttonPanel.Controls.Add(_closeButton);
        buttonPanel.Controls.Add(_newCodeButton);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 10,
            AutoScroll = true,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        for (var i = 0; i < 10; i++)
        {
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        layout.Controls.Add(_titleLabel, 0, 0);
        layout.Controls.Add(_instructionsLabel, 0, 1);
        layout.Controls.Add(_addressesLabel, 0, 2);
        layout.Controls.Add(_codeCaptionLabel, 0, 3);
        layout.Controls.Add(codePanel, 0, 4);
        layout.Controls.Add(statusPanel, 0, 5);
        layout.Controls.Add(_fingerprintCaptionLabel, 0, 6);
        layout.Controls.Add(_fingerprintBox, 0, 7);
        layout.Controls.Add(copyPanel, 0, 8);
        layout.Controls.Add(buttonPanel, 0, 9);
        Controls.Add(layout);

        AcceptButton = _closeButton;
        CancelButton = _closeButton;

        _timer = new System.Windows.Forms.Timer { Interval = 500 };
        _timer.Tick += (_, _) => UpdateState();

        _pairing.GenerateCode();
        UpdateState();
        _timer.Start();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _timer.Stop();
        _pairing.ClearCode();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer?.Dispose();
        }

        base.Dispose(disposing);
    }

    private static string BuildAddressText(int port)
    {
        var lines = NetworkAddresses.GetLanEndpoints(port)
            .Select(endpoint => $"{endpoint.InterfaceName}: {endpoint.Url}")
            .ToList();

        if (lines.Count == 0)
        {
            lines.Add("No LAN IPv4 address found. Connect this PC to Wi-Fi or Ethernet.");
        }

        lines.Add($"This PC only: https://127.0.0.1:{port}");
        return string.Join(Environment.NewLine, lines);
    }

    private void UpdateState()
    {
        var snapshot = _pairing.GetSnapshot();
        var now = DateTimeOffset.UtcNow;

        if (_copyNoticeLabel.Visible && now >= _copyNoticeUntilUtc)
        {
            _copyNoticeLabel.Visible = false;
        }

        switch (snapshot.State)
        {
            case PairingCodeState.Active:
                _displayCode = snapshot.DisplayCode ?? string.Empty;
                _codeLabel.Text = _displayCode;
                _codeLabel.ForeColor = SystemColors.ControlText;
                _copyCodeButton.Enabled = true;
                _statusLabel.ForeColor = SystemColors.ControlText;

                var remaining = snapshot.ExpiresAtUtc!.Value - now;
                if (remaining < TimeSpan.Zero)
                {
                    remaining = TimeSpan.Zero;
                }

                _statusLabel.Text = $"Expires in {(int)remaining.TotalMinutes}:{remaining.Seconds:00}";
                if (remaining <= TimeSpan.FromSeconds(20))
                {
                    _statusLabel.ForeColor = Color.Firebrick;
                }

                _attemptsLabel.Visible = true;
                _attemptsLabel.Text =
                    $"Failed attempts: {snapshot.FailedAttempts} of {snapshot.MaxFailedAttempts} "
                    + $"(the code is invalidated after {snapshot.MaxFailedAttempts} failed attempts)";
                _newCodeButton.Text = "New code";
                break;

            case PairingCodeState.Expired:
                ShowInactiveState("Code expired. Generate a new code.", Color.Firebrick, "New code");
                break;

            case PairingCodeState.Invalidated:
                ShowInactiveState(
                    $"Code invalidated after {snapshot.MaxFailedAttempts} failed attempts. Generate a new code.",
                    Color.Firebrick,
                    "New code");
                break;

            case PairingCodeState.Consumed:
                ShowInactiveState(
                    "Device paired. Generate a new code to pair another device.",
                    Color.DarkGreen,
                    "New code",
                    paired: true);
                break;

            default:
                ShowInactiveState("No active code. Generate a new one.", SystemColors.GrayText, "Generate code");
                break;
        }
    }

    private void ShowInactiveState(string status, Color statusColor, string newCodeText, bool paired = false)
    {
        _displayCode = string.Empty;
        _codeLabel.Text = paired ? "PAIRED" : InactiveCode;
        _codeLabel.ForeColor = paired ? Color.DarkGreen : SystemColors.GrayText;
        _copyCodeButton.Enabled = false;
        _statusLabel.Text = status;
        _statusLabel.ForeColor = statusColor;
        _attemptsLabel.Visible = false;
        _newCodeButton.Text = newCodeText;
    }

    private void CopyText(string? text, string what)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        try
        {
            Clipboard.SetText(text);
            _copyNoticeLabel.Text = $"{what} copied to clipboard.";
            _copyNoticeLabel.Visible = true;
            _copyNoticeUntilUtc = DateTimeOffset.UtcNow.AddSeconds(2);
        }
        catch (ExternalException ex)
        {
            MessageBox.Show(
                this,
                $"Could not access the clipboard: {ex.Message}",
                "Deckhand",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }
}
