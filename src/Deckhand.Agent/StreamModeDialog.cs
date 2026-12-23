using System.Windows.Forms;
using Deckhand.Core.Apps;
using Deckhand.Core.Obs;
using Deckhand.Core.StreamMode;

namespace Deckhand.Agent;

/// <summary>Chooses the scene and the apps that stream mode prepares besides OBS.</summary>
internal sealed class StreamModeDialog : Form
{
    private readonly StreamModeStore _store;
    private readonly ObsService _obs;
    private readonly IReadOnlyList<AppSummary> _apps;
    private readonly ComboBox _sceneBox;
    private readonly CheckedListBox _appList;
    private readonly Label _statusLabel;

    public StreamModeDialog(StreamModeStore store, AppManager apps, ObsService obs)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _obs = obs ?? throw new ArgumentNullException(nameof(obs));
        _apps = apps.GetApps().Where(app => app.Id != "obs").ToList();

        DialogLayout.Apply(this, "Stream mode - Deckhand", new Size(560, 420));

        var intro = DialogLayout.Text(
            "The Stream mode button on the phone starts OBS, selects this scene and starts these apps. "
            + "It never starts the stream.");
        _sceneBox = new ComboBox
        {
            Dock = DockStyle.Fill,
            DropDownStyle = ComboBoxStyle.DropDown,
            MaxLength = 256,
            AccessibleName = "OBS scene",
            Margin = new Padding(0, 0, 0, 8),
        };
        _appList = new CheckedListBox
        {
            Dock = DockStyle.Fill,
            CheckOnClick = true,
            IntegralHeight = false,
            AccessibleName = "Apps to start",
            Margin = new Padding(0, 0, 0, 8),
        };
        _statusLabel = DialogLayout.Text("Start OBS to pick the scene from a list.");

        var saveButton = DialogLayout.Button("Save", (_, _) => Save());
        var cancelButton = DialogLayout.Button("Cancel", null);
        cancelButton.DialogResult = DialogResult.Cancel;
        DialogLayout.Build(
            this,
            [
                intro,
                DialogLayout.Text("Scene (leave empty to keep the current one):"),
                _sceneBox,
                DialogLayout.Text("Apps to start:"),
                _appList,
                _statusLabel,
            ],
            fillRow: 4,
            [cancelButton, saveButton]);
        AcceptButton = saveButton;
        CancelButton = cancelButton;

        var settings = _store.Load();
        _sceneBox.Text = settings?.Scene ?? string.Empty;
        foreach (var app in _apps)
        {
            _appList.Items.Add(app.Name, settings?.Apps.Contains(app.Id) == true);
        }

        Shown += async (_, _) => await LoadScenesAsync();
    }

    private async Task LoadScenesAsync()
    {
        var snapshot = await _obs.GetSnapshotAsync();
        if (IsDisposed || snapshot.State is not { } state)
        {
            return;
        }

        var text = _sceneBox.Text;
        _sceneBox.Items.AddRange(state.Scenes.Select(scene => (object)scene.Name).ToArray());
        _sceneBox.Text = text;
        _statusLabel.Text = "Scenes were read from OBS.";
    }

    private void Save()
    {
        var chosen = _appList.CheckedIndices.Cast<int>().Select(index => _apps[index].Id).ToList();

        // Scene names are matched exactly, so the text is kept as typed.
        var scene = string.IsNullOrWhiteSpace(_sceneBox.Text) ? null : _sceneBox.Text;
        try
        {
            _store.Save(new StreamModeSettings(chosen, scene));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _statusLabel.Text = "The settings could not be saved.";
            return;
        }

        DialogResult = DialogResult.OK;
    }
}
