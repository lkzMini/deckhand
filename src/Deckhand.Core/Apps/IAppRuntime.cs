using Deckhand.Core.Obs;

namespace Deckhand.Core.Apps;

/// <summary>
/// Platform operations for allowlisted apps. Implementations must only act on the supplied
/// local <see cref="AppDefinition"/> and must never accept client-provided paths or arguments.
/// </summary>
public interface IAppRuntime
{
    bool IsRunning(AppDefinition app);

    /// <summary>Starts a stopped app from its local definition.</summary>
    void Start(AppDefinition app);

    /// <summary>
    /// Restores and requests foreground for an existing main window. Returns true when a window
    /// operation was attempted; the caller verifies with <see cref="IsInForeground"/>.
    /// </summary>
    bool TryBringToFront(AppDefinition app);

    /// <summary>
    /// Surfaces an existing single instance (MSIX activation or Squirrel launcher). Never starts a
    /// second instance for a single-instance app.
    /// </summary>
    bool TryActivateExisting(AppDefinition app);

    bool IsInForeground(AppDefinition app);

    bool HasVisibleMainWindow(AppDefinition app);

    /// <summary>Posts WM_CLOSE to the app's main window. Never terminates or escalates.</summary>
    bool TryRequestGracefulClose(AppDefinition app);

    /// <summary>Terminates only processes that belong to this app definition.</summary>
    void ForceTerminate(AppDefinition app);
}

public sealed record AppSummary(
    string Id,
    string Name,
    bool Running,
    AppCloseBehavior CloseBehavior,
    bool ForceCloseAllowed,
    AppKind Kind);

public enum AppKind
{
    App,
    Obs,
    Action,
}

public enum AppLaunchOutcome
{
    Started,
    BroughtToFront,
    AlreadyRunning,
}

public sealed record AppLaunchResult(string Id, bool Running, AppLaunchOutcome Outcome);

public enum AppCloseOutcome
{
    Closed,
    RunningInTray,
    StillRunning,
    AlreadyStopped,
}

public sealed record AppCloseResult(string Id, bool Running, AppCloseOutcome Outcome);

public enum AppForceCloseOutcome
{
    ForceClosed,
    AlreadyStopped,
}

public sealed record AppForceCloseResult(string Id, bool Running, AppForceCloseOutcome Outcome);

public sealed class AppNotFoundException : Exception
{
    public AppNotFoundException(string appId)
        : base($"App '{appId}' is not in the allowlist.")
    {
        AppId = appId;
    }

    public string AppId { get; }
}

public sealed class ForceCloseNotAllowedException : Exception
{
    public ForceCloseNotAllowedException(string appId)
        : base($"Force close is not allowed for app '{appId}'.")
    {
        AppId = appId;
    }

    public string AppId { get; }
}

/// <summary>
/// An action was refused because OBS is busy or its state could not be verified.
/// </summary>
public sealed class ObsBusyException : Exception
{
    public ObsBusyException(ObsActivity activity)
        : base(activity.Describe())
    {
        Activity = activity;
    }

    public ObsActivity Activity { get; }
}

/// <summary>
/// Sanitized application operation failure that is safe to return to an API client.
/// </summary>
public sealed class AppOperationException : Exception
{
    public AppOperationException(string errorCode, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}

/// <param name="Version">Changes whenever the image changes, so devices can cache it.</param>
public sealed record AppIcon(string Version, byte[] Png);
