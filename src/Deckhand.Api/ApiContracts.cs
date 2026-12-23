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

/// <summary>Alert levels are normal, warning or critical.</summary>
public sealed record MonitorResponse(
    string AlertLevel,
    CpuResponse Cpu,
    GpuResponse? Gpu,
    MemoryResponse Memory,
    IReadOnlyList<DiskResponse> Disks,
    NetworkResponse Network,
    IReadOnlyList<TemperatureResponse> Temperatures,
    string SensorService,
    WheaResponse Whea);

public sealed record CpuResponse(double LoadPercent);

public sealed record GpuResponse(string Name, double? LoadPercent);

public sealed record MemoryResponse(long UsedBytes, long TotalBytes);

public sealed record DiskResponse(
    string Name,
    long UsedBytes,
    long TotalBytes,
    double ActivePercent,
    long ReadBytesPerSecond,
    long WriteBytesPerSecond);

public sealed record NetworkResponse(long ReceivedBytesPerSecond, long SentBytesPerSecond);

public sealed record TemperatureResponse(string Name, string Kind, double Celsius, string Level);

/// <summary><c>Available</c> is false when the event log could not be read, which is not "no errors".</summary>
public sealed record WheaResponse(
    bool Available,
    string Level,
    int RecentErrors,
    int RecentCorrected,
    IReadOnlyList<WheaEventResponse> Events);

public sealed record WheaEventResponse(DateTimeOffset TimeUtc, int EventId, string Severity, string Description);
