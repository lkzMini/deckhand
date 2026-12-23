using Deckhand.Core.Apps;
using Deckhand.Core.Obs;

namespace Deckhand.Core.StreamMode;

public enum StreamModeStepStatus
{
    Pending,
    Running,
    Done,
    Failed,
}

/// <param name="Name">App or scene name, for display.</param>
public sealed record StreamModeStep(string Name, StreamModeStepStatus Status, string? ErrorCode = null);

public sealed record StreamModeState(bool Configured, bool Running, IReadOnlyList<StreamModeStep> Steps);

/// <summary>Sanitized failure that is safe to return to an API client.</summary>
public sealed class StreamModeException(string errorCode, string message) : Exception(message)
{
    public string ErrorCode { get; } = errorCode;
}

/// <summary>
/// Gets the PC ready to stream: starts OBS, selects a scene and starts the chosen apps. It never starts
/// the stream, and it does nothing while OBS is already streaming or recording.
/// </summary>
public sealed class StreamModeService
{
    private static readonly TimeSpan ObsStartTimeout = TimeSpan.FromSeconds(40);
    /// <summary>How long the result of a run is worth showing.</summary>
    private static readonly TimeSpan ResultLifetime = TimeSpan.FromMinutes(2);

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    private readonly object _gate = new();
    private readonly StreamModeStore _store;
    private readonly AppManager _apps;
    private readonly ObsService _obs;
    private readonly TimeProvider _timeProvider;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private DateTimeOffset _finishedAt;
    private List<StreamModeStep> _steps = [];
    private bool _running;

    public StreamModeService(
        StreamModeStore store,
        AppManager apps,
        ObsService obs,
        TimeProvider timeProvider,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(apps);
        ArgumentNullException.ThrowIfNull(obs);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _store = store;
        _apps = apps;
        _obs = obs;
        _timeProvider = timeProvider;
        _delay = delay ?? Task.Delay;
    }

    /// <summary>The run in progress, for tests.</summary>
    internal Task Work { get; private set; } = Task.CompletedTask;

    public StreamModeState GetState()
    {
        var configured = _store.Load() is not null;
        lock (_gate)
        {
            var expired = !_running && _timeProvider.GetUtcNow() - _finishedAt > ResultLifetime;
            return new StreamModeState(configured, _running, expired ? [] : _steps.ToList());
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        var settings = _store.Load() ?? throw new StreamModeException(
            "stream_mode_not_configured",
            "Stream mode is not set up on the PC.");
        var allowed = _apps.GetApps();
        var obsApp = allowed.FirstOrDefault(app => app.Id == "obs") ?? throw new StreamModeException(
            "stream_mode_no_obs",
            "OBS is not in the app allowlist.");

        // Switching scenes would show up in a live stream or a recording.
        var snapshot = await _obs.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        if (snapshot.State?.Outputs is { } outputs)
        {
            if (outputs.Stream.Active || outputs.Stream.Reconnecting)
            {
                throw new ObsBusyException(ObsActivity.Streaming);
            }

            if (outputs.Record.Active)
            {
                throw new ObsBusyException(ObsActivity.Recording);
            }
        }

        var chosen = settings.Apps
            .Distinct(StringComparer.Ordinal)
            .Select(id => allowed.FirstOrDefault(app => app.Id == id))
            .Where(app => app is not null && app.Id != obsApp.Id)
            .Select(app => app!)
            .ToList();
        var actions = new List<(string Name, Func<Task<string?>> Run)> { (obsApp.Name, () => StartObsAsync(obsApp.Id)) };
        if (!string.IsNullOrWhiteSpace(settings.Scene))
        {
            actions.Add(($"Scene \"{settings.Scene}\"", () => SelectSceneAsync(settings.Scene)));
        }

        actions.AddRange(chosen.Select(app => (app.Name, (Func<Task<string?>>)(() => StartAppAsync(app.Id)))));
        lock (_gate)
        {
            if (_running)
            {
                return;
            }

            _running = true;
            _steps = actions.Select(action => new StreamModeStep(action.Name, StreamModeStepStatus.Pending)).ToList();
            Work = Task.Run(() => RunAsync(actions));
        }
    }

    private async Task RunAsync(List<(string Name, Func<Task<string?>> Run)> actions)
    {
        for (var index = 0; index < actions.Count; index++)
        {
            Update(index, StreamModeStepStatus.Running, null);
            string? error;
            try
            {
                error = await actions[index].Run().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                error = ex switch
                {
                    AppOperationException app => app.ErrorCode,
                    ObsOperationException obs => obs.ErrorCode,
                    _ => "launch_failed",
                };
            }

            Update(index, error is null ? StreamModeStepStatus.Done : StreamModeStepStatus.Failed, error);
        }

        lock (_gate)
        {
            _running = false;
            _finishedAt = _timeProvider.GetUtcNow();
        }
    }

    private void Update(int index, StreamModeStepStatus status, string? error)
    {
        lock (_gate)
        {
            _steps[index] = _steps[index] with { Status = status, ErrorCode = error };
        }
    }

    private async Task<string?> StartObsAsync(string id)
    {
        await _apps.LaunchAsync(id).ConfigureAwait(false);
        var attempts = (int)(ObsStartTimeout / PollInterval);
        for (var attempt = 0; ; attempt++)
        {
            var snapshot = await _obs.GetSnapshotAsync().ConfigureAwait(false);
            switch (snapshot.Status)
            {
                case ObsConnectionStatus.Connected:
                    return null;
                case ObsConnectionStatus.PasswordRequired:
                    return "obs_password_required";
                case ObsConnectionStatus.AuthenticationFailed:
                    return "obs_authentication_failed";
            }

            if (attempt >= attempts)
            {
                return "obs_unavailable";
            }

            await _delay(PollInterval, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task<string?> SelectSceneAsync(string scene)
    {
        await _obs.ActivateSceneByNameAsync(scene).ConfigureAwait(false);
        return null;
    }

    /// <summary>An app that is already running is left as it is, so it does not cover OBS.</summary>
    private async Task<string?> StartAppAsync(string id)
    {
        if (_apps.GetApps().Any(app => app.Id == id && app.Running))
        {
            return null;
        }

        await _apps.LaunchAsync(id).ConfigureAwait(false);
        return null;
    }
}
