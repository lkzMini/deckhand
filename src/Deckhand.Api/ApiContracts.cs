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
    bool ForceCloseAllowed,
    string Kind,
    string? IconVersion = null);

public sealed record AppLaunchResponse(string Id, bool Running, string Outcome);

public sealed record AppCloseResponse(string Id, bool Running, string Outcome);

public sealed record AppForceCloseResponse(string Id, bool Running, string Outcome);

/// <summary>Body of actions that the client must confirm with the user first.</summary>
public sealed record ConfirmRequest(bool Confirm);

/// <summary>
/// <c>Connection</c> is connected, notRunning, passwordRequired, authenticationFailed or unavailable.
/// The fields after <c>StreamMode</c> are present only when connected.
/// </summary>
public sealed record ObsResponse(
    string Connection,
    StreamModeResponse StreamMode,
    ObsStreamResponse? Stream = null,
    ObsRecordResponse? Record = null,
    bool? ReplayBufferActive = null,
    bool? VirtualCameraActive = null,
    string? CurrentSceneId = null,
    IReadOnlyList<ObsSceneResponse>? Scenes = null,
    IReadOnlyList<ObsInputResponse>? Inputs = null,
    IReadOnlyList<ObsActionResponse>? Actions = null);

/// <summary>A deck action chosen on the PC: stream, record, pause or streamMode.</summary>
public sealed record ObsActionResponse(string Id, string? Label);

/// <summary>Step status is pending, running, done or failed.</summary>
public sealed record StreamModeResponse(bool Configured, bool Running, IReadOnlyList<StreamModeStepResponse> Steps);

public sealed record StreamModeStepResponse(string Name, string Status, string? Error);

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

public sealed record PcResponse(PowerResponse Power, AudioResponse Audio);

/// <summary>Actions are lock, sleep, restart and shutdown.</summary>
public sealed record PowerResponse(PendingPowerResponse? Pending, PowerFailureResponse? LastFailure);

public sealed record PendingPowerResponse(string Action, int SecondsRemaining);

public sealed record PowerFailureResponse(string Action, string Error);

/// <summary>A part is omitted when the PC has no such default device.</summary>
public sealed record AudioResponse(OutputVolumeResponse? Output, MicrophoneResponse? Microphone);

public sealed record OutputVolumeResponse(int Percent, bool Muted);

public sealed record MicrophoneResponse(bool Muted);

public sealed record VolumeRequest(int? Percent);

public sealed record ShareLinkRequest(string? Url);

public sealed record ShareTextRequest(string? Text);

public sealed record ShareResponse(string Outcome);

/// <summary>
/// Phase is idle, scanning or upgrading. Item status is available, queued, upgrading, done,
/// restartRequired, failed or cancelled.
/// </summary>
public sealed record WingetResponse(
    string Phase,
    DateTimeOffset? ScannedAtUtc,
    string? ScanError,
    bool Cancelling,
    IReadOnlyList<WingetItemResponse> Items);

public sealed record WingetItemResponse(
    string Id,
    string Name,
    string InstalledVersion,
    string AvailableVersion,
    string Status,
    string? Error);

/// <summary>Ids must come from the last list. Selecting everything also needs <c>ConfirmAll</c>.</summary>
public sealed record WingetUpgradeRequest(IReadOnlyList<string>? Ids, bool Confirm, bool ConfirmAll);
