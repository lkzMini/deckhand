namespace Deckhand.Api;

public sealed record PairRequest(string? Code, string? DeviceName);

public sealed record PairResponse(string Token, string DeviceId, string DeviceName);

public sealed record ErrorResponse(string Error, string Message, int? RetryAfterSeconds = null);

public sealed record StatusResponse(string Status, AgentInfo Agent, DateTimeOffset ServerTimeUtc, DeviceSummary Device);

public sealed record AgentInfo(string Name, string Version);

public sealed record DeviceSummary(string Id, string Name);
