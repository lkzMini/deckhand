namespace Deckhand.Core.Obs;

public enum ObsConnectionStatus
{
    Connected,
    NotRunning,
    PasswordRequired,
    AuthenticationFailed,

    /// <summary>OBS is running but its WebSocket server did not answer usefully.</summary>
    Unavailable,
}

/// <summary>A scene. <see cref="Id"/> is an opaque id derived locally from the name.</summary>
public sealed record ObsScene(string Id, string Name);

/// <param name="InMixer">Whether the OBS audio mixer shows this input right now.</param>
public sealed record ObsAudioInput(string Id, string Name, bool Muted, bool InMixer = true);

public sealed record ObsStreamState(bool Active, bool Reconnecting, long DurationMs);

public sealed record ObsRecordState(bool Active, bool Paused, long DurationMs);

/// <summary>
/// Output activity. Replay buffer and virtual camera are null when OBS has them disabled or not installed.
/// </summary>
public sealed record ObsOutputs(
    ObsStreamState Stream,
    ObsRecordState Record,
    bool? ReplayBufferActive,
    bool? VirtualCameraActive);

public sealed record ObsStudioState(
    string? CurrentSceneId,
    IReadOnlyList<ObsScene> Scenes,
    IReadOnlyList<ObsAudioInput> AudioInputs,
    ObsOutputs Outputs);

public sealed record ObsSnapshot(ObsConnectionStatus Status, ObsStudioState? State);

/// <summary>Whether it is safe to ask OBS to exit, or to suspend or power off the PC under it.</summary>
public enum ObsActivity
{
    NotRunning,
    Idle,
    Streaming,
    Recording,
    ReplayBufferActive,
    VirtualCameraActive,

    /// <summary>OBS is running but its state could not be verified, so it must be assumed busy.</summary>
    Unverified,
}

public static class ObsActivityExtensions
{
    public static bool IsSafeToInterrupt(this ObsActivity activity) =>
        activity is ObsActivity.NotRunning or ObsActivity.Idle;

    public static string ErrorCode(this ObsActivity activity) => activity switch
    {
        ObsActivity.Streaming => "obs_streaming",
        ObsActivity.Recording => "obs_recording",
        ObsActivity.ReplayBufferActive => "obs_replay_buffer_active",
        ObsActivity.VirtualCameraActive => "obs_virtual_camera_active",
        _ => "obs_state_unverified",
    };

    public static string Describe(this ObsActivity activity) => activity switch
    {
        ObsActivity.Streaming => "OBS is streaming.",
        ObsActivity.Recording => "OBS is recording.",
        ObsActivity.ReplayBufferActive => "The OBS replay buffer is active and may hold unsaved footage.",
        ObsActivity.VirtualCameraActive => "The OBS virtual camera is in use.",
        ObsActivity.Unverified => "OBS is running but its state could not be verified.",
        _ => "OBS is idle.",
    };
}

/// <summary>Sanitized OBS failure that is safe to return to an API client.</summary>
public sealed class ObsOperationException : Exception
{
    public ObsOperationException(string errorCode, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorCode = errorCode;
    }

    public string ErrorCode { get; }
}

/// <summary>Reports whether an OBS process is running on this PC.</summary>
public interface IObsProcessProbe
{
    bool IsRunning();
}
