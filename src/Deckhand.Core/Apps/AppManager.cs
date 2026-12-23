using System.Collections.Concurrent;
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

    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);
    private volatile IReadOnlyList<AppDefinition> _apps = [];
    private readonly IAppRuntime _runtime;
    private readonly Func<CancellationToken, Task<ObsActivity>> _getObsActivity;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public AppManager(
        IReadOnlyList<AppDefinition> apps,
        IAppRuntime runtime,
        Func<CancellationToken, Task<ObsActivity>> getObsActivity,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(getObsActivity);

        Replace(apps);
        _runtime = runtime;
        _getObsActivity = getObsActivity;
        _delay = delay ?? ((duration, cancellationToken) => Task.Delay(duration, cancellationToken));
    }

    /// <summary>Applies an edited, already validated list. Operations in progress finish on the old entry.</summary>
    public void Replace(IReadOnlyList<AppDefinition> apps)
    {
        ArgumentNullException.ThrowIfNull(apps);
        var copy = apps.ToList();
        var duplicate = copy.GroupBy(app => app.Id, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new ArgumentException($"Duplicate app id '{duplicate.Key}'.", nameof(apps));
        }

        _apps = copy;
    }

    public AppDefinition? Find(string id) =>
        _apps.FirstOrDefault(app => string.Equals(app.Id, id, StringComparison.Ordinal));

    public IReadOnlyList<AppSummary> GetApps() =>
        _apps.Select(app => new AppSummary(
            app.Id,
            app.Name,
            !app.IsAction && _runtime.IsRunning(app),
            app.CloseBehavior,
            app.CanForceClose,
            app.IsObs ? AppKind.Obs : app.IsAction ? AppKind.Action : AppKind.App)).ToList();

    public async Task<AppLaunchResult> LaunchAsync(string id, CancellationToken cancellationToken = default)
    {
        var app = GetApp(id);
        var gate = _gates.GetOrAdd(app.Id, _ => new SemaphoreSlim(1, 1));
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
        var gate = _gates.GetOrAdd(app.Id, _ => new SemaphoreSlim(1, 1));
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

        var gate = _gates.GetOrAdd(app.Id, _ => new SemaphoreSlim(1, 1));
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
        if (!app.IsAction && _runtime.IsRunning(app))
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

        if (!app.IsAction && !await WaitUntilSafeAsync(
                () => _runtime.IsRunning(app),
                StartupTimeout,
                cancellationToken).ConfigureAwait(false))
        {
            throw new AppOperationException("launch_failed", "The app did not start in time.");
        }

        return new AppLaunchResult(app.Id, Running: !app.IsAction, AppLaunchOutcome.Started);
    }

    private async Task<AppCloseResult> CloseCoreAsync(
        AppDefinition app,
        CancellationToken cancellationToken)
    {
        if (app.IsAction || !_runtime.IsRunning(app))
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
        return _apps.FirstOrDefault(app => string.Equals(app.Id, id, StringComparison.Ordinal))
            ?? throw new AppNotFoundException(id ?? string.Empty);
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
