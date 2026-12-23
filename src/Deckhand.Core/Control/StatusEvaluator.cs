using Deckhand.Core.Obs;

namespace Deckhand.Core.Control;

public enum FirewallState
{
    Allowed,
    NoRule,
    Blocked,
    Unknown,
}

public enum NetworkProfileState
{
    Private,
    Public,
    Unknown,
}

public enum SensorState
{
    Connected,
    DriverMissing,
    Stopped,
    NotInstalled,
}

/// <summary>Everything the status page is computed from.</summary>
public sealed record StatusInputs(
    string? ServerError,
    string Address,
    FirewallState Firewall,
    NetworkProfileState Network,
    bool ObsConfigured,
    ObsConnectionStatus Obs,
    SensorState Sensor,
    int DeviceCount);

public static class StatusEvaluator
{
    public static IReadOnlyList<StatusCheck> Evaluate(StatusInputs inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        return
        [
            inputs.ServerError is null
                ? new("agent", CheckSeverity.Ok, "running", inputs.Address)
                : new("agent", CheckSeverity.Error, "server_failed", inputs.ServerError),
            inputs.Firewall switch
            {
                FirewallState.Allowed => new("firewall", CheckSeverity.Ok, "allowed"),
                FirewallState.Blocked => new("firewall", CheckSeverity.Warning, "blocked"),
                FirewallState.NoRule => new("firewall", CheckSeverity.Warning, "no_rule"),
                _ => new("firewall", CheckSeverity.Info, "unknown"),
            },
            inputs.Network switch
            {
                NetworkProfileState.Private => new("network", CheckSeverity.Ok, "private"),
                NetworkProfileState.Public => new("network", CheckSeverity.Warning, "public"),
                _ => new("network", CheckSeverity.Info, "unknown"),
            },
            Obs(inputs),
            inputs.Sensor switch
            {
                SensorState.Connected => new("sensor", CheckSeverity.Ok, "connected"),
                SensorState.DriverMissing => new("sensor", CheckSeverity.Info, "driver_missing"),
                SensorState.Stopped => new("sensor", CheckSeverity.Warning, "stopped"),
                _ => new("sensor", CheckSeverity.Info, "not_installed"),
            },
            inputs.DeviceCount > 0
                ? new("devices", CheckSeverity.Ok, "paired")
                : new("devices", CheckSeverity.Info, "none"),
        ];
    }

    public static CheckSeverity Overall(IReadOnlyList<StatusCheck> checks) =>
        checks.Count == 0 ? CheckSeverity.Ok : checks.Max(check => check.Severity);

    private static StatusCheck Obs(StatusInputs inputs) => inputs.Obs switch
    {
        _ when !inputs.ObsConfigured => new("obs", CheckSeverity.Info, "not_configured"),
        ObsConnectionStatus.Connected => new("obs", CheckSeverity.Ok, "connected"),
        // A closed OBS is normal.
        ObsConnectionStatus.NotRunning => new("obs", CheckSeverity.Ok, "closed"),
        ObsConnectionStatus.PasswordRequired => new("obs", CheckSeverity.Warning, "password_required"),
        ObsConnectionStatus.AuthenticationFailed => new("obs", CheckSeverity.Warning, "authentication_failed"),
        _ => new("obs", CheckSeverity.Warning, "unavailable"),
    };
}
