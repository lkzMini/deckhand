using Deckhand.Core.Obs;

namespace Deckhand.Core.Apps;

/// <summary>
/// Orchestrates launch, graceful close and explicit force close for allowlisted apps.
/// Operations for the same app are serialized so concurrent requests never race to start or
/// terminate the app more than once.
/// </summary>
public sealed class AppManager
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan ForegroundTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan GracefulCloseTimeout = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan ForceCloseTimeout = TimeSpan.FromSeconds(2);

    private readonly IReadOnlyList<AppDefinition> _apps;
    private readonly Dictionary<string, AppDefinition> _byId;
    private readonly Dictionary<string, SemaphoreSlim> _gates;
    private readonly IAppRuntime _runtime;
    private readonly Func<CancellationToken, Task<ObsActivity>> _getObsActivity;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public AppManager(
        IReadOnlyList<AppDefinition> apps,
        IAppRuntime runtime,
        Func<CancellationToken, Task<ObsActivity>> getObsActivity,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(apps);
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(getObsActivity);

        _apps = apps.ToList();
        _byId = new Dictionary<string, AppDefinition>(StringComparer.Ordinal);
        _gates = new Dictionary<string, SemaphoreSlim>(StringComparer.Ordinal);
        foreach (var app in _apps)
        {
            if (!_byId.TryAdd(app.Id, app))
            {
                throw new ArgumentException($"Duplicate app id '{app.Id}'.", nameof(apps));
            }

            _gates[app.Id] = new SemaphoreSlim(1, 1);
        }

        _runtime = runtime;
        _getObsActivity = getObsActivity;
        _delay = delay ?? ((duration, cancellationToken) => Task.Delay(duration, cancellationToken));
    }

    public IReadOnlyList<AppSummary> GetApps()
    {
        var result = new List<AppSummary>(_apps.Count);
        foreach (var app in _apps)
        {
            result.Add(new AppSummary(
                app.Id,
                app.Name,
                _runtime.IsRunning(app),
                app.CloseBehavior,
                app.CanForceClose));
        }

        return result;
    }

    public async Task<AppLaunchResult> LaunchAsync(string id, CancellationToken cancellationToken = default)
    {
        var app = GetApp(id);
        var gate = _gates[app.Id];
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await LaunchCoreAsync(app, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<AppCloseResult> CloseAsync(string id, CancellationToken cancellationToken = default)
    {
        var app = GetApp(id);
        var gate = _gates[app.Id];
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await CloseCoreAsync(app, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<AppForceCloseResult> ForceCloseAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        var app = GetApp(id);
        if (!app.CanForceClose)
        {
            throw new ForceCloseNotAllowedException(app.Id);
        }

        var gate = _gates[app.Id];
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ForceCloseCoreAsync(app, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<AppLaunchResult> LaunchCoreAsync(
        AppDefinition app,
        CancellationToken cancellationToken)
    {
        if (_runtime.IsRunning(app))
        {
            if (TryBringToFrontVerified(app))
            {
                return new AppLaunchResult(app.Id, Running: true, AppLaunchOutcome.BroughtToFront);
            }

            // Tray-hidden MSIX and Squirrel apps must be surfaced via their normal single-instance activation.
            if (app.Launch.Type != AppLaunchKind.Executable)
            {
                try
                {
                    _runtime.TryActivateExisting(app);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // If activation is not possible, report that the app is already running.
                }

                if (await WaitUntilSafeAsync(
                        () => _runtime.IsInForeground(app),
                        ForegroundTimeout,
                        cancellationToken).ConfigureAwait(false))
                {
                    return new AppLaunchResult(app.Id, Running: true, AppLaunchOutcome.BroughtToFront);
                }
            }

            return new AppLaunchResult(app.Id, Running: true, AppLaunchOutcome.AlreadyRunning);
        }

        try
        {
            _runtime.Start(app);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new AppOperationException(
                "launch_failed",
                "The app could not be launched.",
                ex);
        }

        if (!await WaitUntilSafeAsync(
                () => _runtime.IsRunning(app),
                StartupTimeout,
                cancellationToken).ConfigureAwait(false))
        {
            throw new AppOperationException("launch_failed", "The app did not start in time.");
        }

        return new AppLaunchResult(app.Id, Running: true, AppLaunchOutcome.Started);
    }

    private async Task<AppCloseResult> CloseCoreAsync(
        AppDefinition app,
        CancellationToken cancellationToken)
    {
        if (!_runtime.IsRunning(app))
        {
            return new AppCloseResult(app.Id, Running: false, AppCloseOutcome.AlreadyStopped);
        }

        // Checked immediately before the close message; OBS is left alone unless it is verifiably idle.
        if (app.IsObs)
        {
            var activity = await _getObsActivity(cancellationToken).ConfigureAwait(false);
            if (!activity.IsSafeToInterrupt())
            {
                throw new ObsBusyException(activity);
            }
        }

        // A tray-hidden app has no visible window to close; it is already in its tray state.
        if (app.CloseBehavior == AppCloseBehavior.MinimizeToTray
            && !_runtime.HasVisibleMainWindow(app))
        {
            return new AppCloseResult(app.Id, Running: true, AppCloseOutcome.RunningInTray);
        }

        bool requested;
        try
        {
            requested = _runtime.TryRequestGracefulClose(app);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new AppOperationException(
                "close_failed",
                "The app could not be asked to close.",
                ex);
        }

        if (!requested)
        {
            return app.CloseBehavior == AppCloseBehavior.MinimizeToTray
                ? new AppCloseResult(app.Id, Running: true, AppCloseOutcome.RunningInTray)
                : new AppCloseResult(app.Id, Running: true, AppCloseOutcome.StillRunning);
        }

        var stopped = await WaitUntilSafeAsync(
            () => !_runtime.IsRunning(app),
            GracefulCloseTimeout,
            cancellationToken).ConfigureAwait(false);

        if (stopped)
        {
            return new AppCloseResult(app.Id, Running: false, AppCloseOutcome.Closed);
        }

        return app.CloseBehavior == AppCloseBehavior.MinimizeToTray
            ? new AppCloseResult(app.Id, Running: true, AppCloseOutcome.RunningInTray)
            : new AppCloseResult(app.Id, Running: true, AppCloseOutcome.StillRunning);
    }

    private async Task<AppForceCloseResult> ForceCloseCoreAsync(
        AppDefinition app,
        CancellationToken cancellationToken)
    {
        if (!_runtime.IsRunning(app))
        {
            return new AppForceCloseResult(app.Id, Running: false, AppForceCloseOutcome.AlreadyStopped);
        }

        try
        {
            _runtime.ForceTerminate(app);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new AppOperationException(
                "force_close_failed",
                "The app could not be force closed.",
                ex);
        }

        if (!await WaitUntilSafeAsync(
                () => !_runtime.IsRunning(app),
                ForceCloseTimeout,
                cancellationToken).ConfigureAwait(false))
        {
            throw new AppOperationException("force_close_failed", "The app could not be force closed.");
        }

        return new AppForceCloseResult(app.Id, Running: false, AppForceCloseOutcome.ForceClosed);
    }

    private bool TryBringToFrontVerified(AppDefinition app)
    {
        try
        {
            return _runtime.TryBringToFront(app) && _runtime.IsInForeground(app);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    private AppDefinition GetApp(string id)
    {
        if (string.IsNullOrEmpty(id) || !_byId.TryGetValue(id, out var app))
        {
            throw new AppNotFoundException(id ?? string.Empty);
        }

        return app;
    }

    private async Task<bool> WaitUntilSafeAsync(
        Func<bool> condition,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        try
        {
            return await WaitUntilAsync(condition, timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    private async Task<bool> WaitUntilAsync(
        Func<bool> condition,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (condition())
        {
            return true;
        }

        var attempts = Math.Max(
            1,
            (int)Math.Ceiling(timeout.TotalMilliseconds / PollInterval.TotalMilliseconds));
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _delay(PollInterval, cancellationToken).ConfigureAwait(false);
            if (condition())
            {
                return true;
            }
        }

        return false;
    }
}
