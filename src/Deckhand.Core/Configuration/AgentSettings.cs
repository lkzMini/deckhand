namespace Deckhand.Core.Configuration;

/// <summary>
/// User-editable agent settings stored in %LOCALAPPDATA%\Deckhand\settings.json.
/// </summary>
public sealed record AgentSettings
{
    public const int DefaultPort = 47470;

    /// <summary>
    /// TCP port for the HTTPS API. Edit settings.json while the agent is stopped to change it.
    /// </summary>
    public int Port { get; init; } = DefaultPort;

    /// <summary>
    /// SHA-1 thumbprint of the agent certificate in CurrentUser\My. Managed by the agent.
    /// </summary>
    public string? CertificateThumbprint { get; init; }

    /// <summary>Whether the first-run guide was finished or dismissed.</summary>
    public bool GuideCompleted { get; init; }
}
