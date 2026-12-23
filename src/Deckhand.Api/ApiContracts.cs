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
