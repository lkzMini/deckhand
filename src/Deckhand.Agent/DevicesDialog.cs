using System.Windows.Forms;
using Deckhand.Core.Devices;

namespace Deckhand.Agent;

internal sealed class DevicesDialog : Form
{
    private readonly DeviceStore _devices;
    private readonly ListView _listView;
    private readonly Label _emptyLabel;
    private readonly Button _revokeButton;

    public DevicesDialog(DeviceStore devices)
    {
        _devices = devices ?? throw new ArgumentNullException(nameof(devices));

        Text = "Paired devices - Deckhand";
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9.5f);
        ClientSize = new Size(660, 400);
        MinimumSize = new Size(520, 300);
        Padding = new Padding(16);

        var introLabel = new Label
        {
            Text = "Paired devices can call the Deckhand API with their own token. "
                + "Revoking a device invalidates its token immediately; pair it again with a new code to restore access.",
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 0, 8),
        };

        _emptyLabel = new Label
        {
            Text = "No devices paired yet. Use \"Pair a device...\" from the tray menu.",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Visible = false,
            Margin = new Padding(0, 0, 0, 8),
        };

        _listView = new ListView
        {
            View = View.Details,
            FullRowSelect = true,
            HideSelection = false,
            MultiSelect = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            Dock = DockStyle.Fill,
        };
        _listView.Columns.Add("Device", 260);
        _listView.Columns.Add("Paired", 165);
        _listView.Columns.Add("Last used", 165);
        _listView.SelectedIndexChanged += (_, _) => UpdateSelection();

        _revokeButton = new Button
        {
            Text = "Revoke selected",
            AutoSize = true,
            MinimumSize = new Size(130, 32),
            Enabled = false,
        };
        _revokeButton.Click += (_, _) => RevokeSelected();

        var closeButton = new Button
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
            Margin = new Padding(0, 8, 0, 0),
        };
        buttonPanel.Controls.Add(closeButton);
        buttonPanel.Controls.Add(_revokeButton);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        layout.Controls.Add(introLabel, 0, 0);
        layout.Controls.Add(_emptyLabel, 0, 1);
        layout.Controls.Add(_listView, 0, 2);
        layout.Controls.Add(buttonPanel, 0, 3);
        Controls.Add(layout);

        AcceptButton = closeButton;
        CancelButton = closeButton;

        RefreshList();
    }

    private void RefreshList()
    {
        var devices = _devices.ListDevices();
        _listView.BeginUpdate();
        try
        {
            _listView.Items.Clear();
            foreach (var device in devices)
            {
                var item = new ListViewItem(device.Name) { Tag = device };
                item.SubItems.Add(device.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
                item.SubItems.Add(device.LastUsedAtUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "Never");
                _listView.Items.Add(item);
            }
        }
        finally
        {
            _listView.EndUpdate();
        }

        _emptyLabel.Visible = devices.Count == 0;
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        _revokeButton.Enabled = _listView.SelectedItems.Count > 0;
    }

    private void RevokeSelected()
    {
        if (_listView.SelectedItems.Count == 0 || _listView.SelectedItems[0].Tag is not DeviceInfo device)
        {
            return;
        }

        var answer = MessageBox.Show(
            this,
            $"Revoke \"{device.Name}\"?\n\nThe device will need a new pairing code to reconnect.",
            "Revoke device",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning,
            MessageBoxDefaultButton.Button2);

        if (answer != DialogResult.Yes)
        {
            return;
        }

        try
        {
            _devices.Revoke(device.Id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(
                this,
                $"Could not save the device list: {ex.Message}",
                "Deckhand",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }

        RefreshList();
    }
}
