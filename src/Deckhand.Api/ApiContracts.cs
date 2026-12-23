namespace Deckhand.Api;

public sealed record PairRequest(string? Code, string? DeviceName);

public sealed record PairResponse(string Token, string DeviceId, string DeviceName);

public sealed record ErrorResponse(string Error, string Message, int? RetryAfterSeconds = null);

public sealed record StatusResponse(string Status, AgentInfo Agent, DateTimeOffset ServerTimeUtc, DeviceSummary Device);

public sealed record AgentInfo(string Name, string Version);

public sealed record DeviceSummary(string Id, string Name);

public sealed record AppsResponse(IReadOnlyList<AppSummaryResponse> Apps);

public sealed record AppSummaryResponse(
    string Id,
    string Name,
    bool Running,
    string CloseBehavior,
    bool ForceCloseAllowed);

public sealed record AppLaunchResponse(string Id, bool Running, string Outcome);

public sealed record AppCloseResponse(string Id, bool Running, string Outcome);

public sealed record AppForceCloseResponse(string Id, bool Running, string Outcome);

/// <summary>Body of actions that the client must confirm with the user first.</summary>
public sealed record ConfirmRequest(bool Confirm);

/// <summary>
/// <c>Connection</c> is connected, notRunning, passwordRequired, authenticationFailed or unavailable.
/// The remaining fields are present only when connected.
/// </summary>
public sealed record ObsResponse(
    string Connection,
    ObsStreamResponse? Stream = null,
    ObsRecordResponse? Record = null,
    bool? ReplayBufferActive = null,
    bool? VirtualCameraActive = null,
    string? CurrentSceneId = null,
    IReadOnlyList<ObsSceneResponse>? Scenes = null,
    IReadOnlyList<ObsInputResponse>? Inputs = null);

public sealed record ObsStreamResponse(bool Active, bool Reconnecting, long DurationMs);

public sealed record ObsRecordResponse(bool Active, bool Paused, long DurationMs);

public sealed record ObsSceneResponse(string Id, string Name);

public sealed record ObsInputResponse(string Id, string Name, bool Muted);
