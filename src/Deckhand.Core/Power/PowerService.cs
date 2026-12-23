using Deckhand.Core.Apps;
using Deckhand.Core.Obs;

namespace Deckhand.Core.Power;

public enum PowerAction
{
    Lock,
    Sleep,
    Restart,
    ShutDown,
}

/// <summary>Performs a power action for real. Tests use a fake.</summary>
public interface IPowerRuntime
{
    void Execute(PowerAction action);
}

public sealed record PendingPowerAction(PowerAction Action, DateTimeOffset ExecuteAtUtc);

/// <summary>What happened to the last scheduled action that did not go through.</summary>
public sealed record PowerFailure(PowerAction Action, string ErrorCode);

public sealed record PowerState(PendingPowerAction? Pending, PowerFailure? LastFailure);

/// <summary>Sanitized power failure that is safe to return to an API client.</summary>
public sealed class PowerOperationException(string errorCode, string message, Exception? innerException = null)
    : Exception(message, innerException)
{
    public string ErrorCode { get; } = errorCode;
}

/// <summary>
/// Lock, sleep, restart and shut down. Restart and shutdown wait so they can be cancelled from the
/// phone or the tray. Nothing that would interrupt a busy OBS or a running upgrade is allowed, and that
/// is checked again when the time is up.
/// </summary>
public sealed class PowerService
{
    public static readonly TimeSpan CancelWindow = TimeSpan.FromSeconds(30);

    /// <summary>Lets the response reach the phone before the network goes down.</summary>
    private static readonly TimeSpan SleepDelay = TimeSpan.FromSeconds(2);

    private const string InstallingCode = "upgrade_running";

    private readonly object _gate = new();
    private readonly IPowerRuntime _runtime;
    private readonly Func<CancellationToken, Task<ObsActivity>> _getObsActivity;
    private readonly Func<bool> _isInstalling;
    private readonly TimeProvider _timeProvider;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private PendingPowerAction? _pending;
    private CancellationTokenSource? _pendingCancellation;
    private PowerFailure? _lastFailure;

    public PowerService(
        IPowerRuntime runtime,
        Func<CancellationToken, Task<ObsActivity>> getObsActivity,
        Func<bool> isInstalling,
        TimeProvider timeProvider,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(getObsActivity);
        ArgumentNullException.ThrowIfNull(isInstalling);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _runtime = runtime;
        _getObsActivity = getObsActivity;
        _isInstalling = isInstalling;
        _timeProvider = timeProvider;
        _delay = delay ?? Task.Delay;
    }

    /// <summary>Raised on any thread when an action is scheduled, cancelled, performed or refused.</summary>
    public event Action<PowerState>? Changed;

    /// <summary>The scheduled action in progress, for tests.</summary>
    internal Task Countdown { get; private set; } = Task.CompletedTask;

    public PowerState GetState()
    {
        lock (_gate)
        {
            return new PowerState(_pending, _lastFailure);
        }
    }

    /// <exception cref="ObsBusyException">OBS would be interrupted.</exception>
    /// <exception cref="PowerOperationException">Another action is pending, or Windows refused.</exception>
    public async Task<PowerState> RequestAsync(PowerAction action, CancellationToken cancellationToken = default)
    {
        if (action == PowerAction.Lock)
        {
            Execute(action);
            return GetState();
        }

        ThrowIfPending();
        var activity = await _getObsActivity(cancellationToken).ConfigureAwait(false);
        if (!activity.IsSafeToInterrupt())
        {
            throw new ObsBusyException(activity);
        }

        if (_isInstalling())
        {
            throw new PowerOperationException(InstallingCode, "An app upgrade is still running.");
        }

        var delay = action == PowerAction.Sleep ? SleepDelay : CancelWindow;
        PowerState state;
        lock (_gate)
        {
            ThrowIfPending();
            _lastFailure = null;
            _pending = new PendingPowerAction(action, _timeProvider.GetUtcNow() + delay);
            _pendingCancellation = new CancellationTokenSource();
            state = new PowerState(_pending, null);
            Countdown = RunAsync(_pending, delay, _pendingCancellation);
        }

        Changed?.Invoke(state);
        return state;
    }

    /// <summary>Returns false when nothing was pending.</summary>
    public bool Cancel()
    {
        lock (_gate)
        {
            if (_pending is null)
            {
                return false;
            }

            _pending = null;
            _pendingCancellation!.Cancel();
        }

        Changed?.Invoke(GetState());
        return true;
    }

    private async Task RunAsync(PendingPowerAction pending, TimeSpan delay, CancellationTokenSource cancellation)
    {
        // Never run the rest inside the caller's lock.
        await Task.Yield();
        string? error = null;
        try
        {
            await _delay(delay, cancellation.Token).ConfigureAwait(false);
            var activity = await _getObsActivity(cancellation.Token).ConfigureAwait(false);
            if (!activity.IsSafeToInterrupt())
            {
                error = activity.ErrorCode();
            }
            else if (_isInstalling())
            {
                error = InstallingCode;
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception)
        {
            error = ObsActivity.Unverified.ErrorCode();
        }

        lock (_gate)
        {
            // Cancelled at the last moment. From here on it cannot be cancelled any more.
            if (!ReferenceEquals(_pending, pending))
            {
                return;
            }

            _pending = null;
        }

        try
        {
            if (error is null)
            {
                Execute(pending.Action);
            }
        }
        catch (PowerOperationException ex)
        {
            error = ex.ErrorCode;
        }

        lock (_gate)
        {
            _lastFailure = error is null ? null : new PowerFailure(pending.Action, error);
        }

        cancellation.Dispose();
        Changed?.Invoke(GetState());
    }

    private void Execute(PowerAction action)
    {
        try
        {
            _runtime.Execute(action);
        }
        catch (Exception ex)
        {
            throw new PowerOperationException("power_failed", "Windows refused the power action.", ex);
        }
    }

    private void ThrowIfPending()
    {
        lock (_gate)
        {
            if (_pending is not null)
            {
                throw new PowerOperationException("power_action_pending", "Another power action is already pending.");
            }
        }
    }
}
