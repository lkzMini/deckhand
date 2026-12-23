using System.Security.Cryptography.X509Certificates;
using Deckhand.Core.Apps;
using Deckhand.Core.Audio;
using Deckhand.Core.Devices;
using Deckhand.Core.Monitoring;
using Deckhand.Core.Obs;
using Deckhand.Core.Pairing;
using Deckhand.Core.Power;
using Deckhand.Core.Share;
using Deckhand.Core.StreamMode;
using Deckhand.Core.Winget;

namespace Deckhand.Api;

public sealed class DeckhandServerOptions
{
    /// <summary>
    /// TCP port to listen on. Port 0 asks Kestrel for an ephemeral port (used by tests).
    /// </summary>
    public required int Port { get; init; }

    public required X509Certificate2 Certificate { get; init; }

    public required DeviceStore Devices { get; init; }

    public required PairingService Pairing { get; init; }

    public required PairingRateLimiter RateLimiter { get; init; }

    public required AppManager Apps { get; init; }

    public required ObsDeckStore ObsDeck { get; init; }

    /// <summary>PNG icon of an app id, or null when it has none. Optional.</summary>
    public Func<string, AppIcon?> Icons { get; init; } = _ => null;

    public required ObsService Obs { get; init; }

    public required MonitorService Monitor { get; init; }

    public required PowerService Power { get; init; }

    public required IAudioRuntime Audio { get; init; }

    public required ShareService Share { get; init; }

    public required WingetService Winget { get; init; }

    public required StreamModeService StreamMode { get; init; }

    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;

    public string AgentName { get; init; } = "Deckhand Agent";

    public string Version { get; init; } =
        typeof(DeckhandServerOptions).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
}
