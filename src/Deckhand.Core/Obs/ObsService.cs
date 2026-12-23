using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Deckhand.Core.Obs;

/// <summary>
/// The fixed set of OBS operations Deckhand supports, over obs-websocket 5.x on loopback only.
/// There is deliberately no way to pass a request type or raw data through this class.
/// </summary>
public sealed class ObsService : IAsyncDisposable
{
    public const int DefaultPort = 4455;

    private const int MaxInputs = 100;
    private const int StatusInvalidResourceState = 604;

    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan SnapshotLifetime = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan AuthenticationRetryDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan StartGracePeriod = TimeSpan.FromSeconds(20);

    private readonly ObsSettingsStore _settings;
    private readonly IObsProcessProbe _process;
    private readonly TimeProvider _time;
    private readonly int _port;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private ObsWebSocketSession? _session;
    private long _sessionSettingsVersion;
    private ObsConnectionStatus? _rejectedStatus;
    private long _rejectedVersion;
    private DateTimeOffset _rejectedAt;
    private ObsSnapshot? _cached;
    private DateTimeOffset _cachedAt;
    private DateTimeOffset? _streamStartedAt;
    private DateTimeOffset? _recordStartedAt;

    public ObsService(
        ObsSettingsStore settings,
        IObsProcessProbe process,
        TimeProvider timeProvider,
        int port = DefaultPort)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(process);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _settings = settings;
        _process = process;
        _time = timeProvider;
        _port = port;
    }

    /// <summary>Returns live state. Requests from several devices within a short window share one read.</summary>
    public Task<ObsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
        RunAsync(
            async () =>
            {
                if (_cached is not null && _time.GetUtcNow() - _cachedAt < SnapshotLifetime)
                {
                    return _cached;
                }

                return await ReadSnapshotAsync().ConfigureAwait(false);
            },
            cancellationToken);

    public Task<ObsSnapshot> StartStreamAsync(CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            state =>
            {
                if (state.Outputs.Stream.Active)
                {
                    return null;
                }

                _streamStartedAt = _time.GetUtcNow();
                return new ObsRequest("StartStream");
            },
            cancellationToken);

    public Task<ObsSnapshot> StopStreamAsync(CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            state =>
            {
                // Also sent shortly after a start, while OBS is still connecting and reports inactive.
                var starting = IsRecent(_streamStartedAt);
                _streamStartedAt = null;
                return state.Outputs.Stream.Active || starting ? new ObsRequest("StopStream") : null;
            },
            cancellationToken);

    public Task<ObsSnapshot> StartRecordAsync(CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            state =>
            {
                if (state.Outputs.Record.Active)
                {
                    return null;
                }

                _recordStartedAt = _time.GetUtcNow();
                return new ObsRequest("StartRecord");
            },
            cancellationToken);

    public Task<ObsSnapshot> StopRecordAsync(CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            state =>
            {
                _recordStartedAt = null;
                return state.Outputs.Record.Active ? new ObsRequest("StopRecord") : null;
            },
            cancellationToken);

    public Task<ObsSnapshot> PauseRecordAsync(CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            state => !state.Outputs.Record.Active
                ? throw new ObsOperationException("obs_not_recording", "OBS is not recording.")
                : state.Outputs.Record.Paused ? null : new ObsRequest("PauseRecord"),
            cancellationToken);

    public Task<ObsSnapshot> ResumeRecordAsync(CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            state => !state.Outputs.Record.Active
                ? throw new ObsOperationException("obs_not_recording", "OBS is not recording.")
                : state.Outputs.Record.Paused ? new ObsRequest("ResumeRecord") : null,
            cancellationToken);

    /// <summary>Activates a scene by the opaque id from a snapshot. Unknown ids are rejected.</summary>
    public Task<ObsSnapshot> ActivateSceneAsync(string sceneId, CancellationToken cancellationToken = default) =>
        ActivateSceneAsync(scene => string.Equals(scene.Id, sceneId, StringComparison.Ordinal), cancellationToken);

    /// <summary>Activates a scene chosen locally on the PC (stream mode).</summary>
    public Task<ObsSnapshot> ActivateSceneByNameAsync(string name, CancellationToken cancellationToken = default) =>
        ActivateSceneAsync(scene => string.Equals(scene.Name, name, StringComparison.Ordinal), cancellationToken);

    public Task<ObsSnapshot> SetInputMutedAsync(
        string inputId,
        bool muted,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            state =>
            {
                var input = state.AudioInputs.FirstOrDefault(item => item.Id == inputId)
                    ?? throw new ObsOperationException("obs_input_not_found", "That audio input is no longer in OBS.");
                return new ObsRequest("SetInputMute", new { inputName = input.Name, inputMuted = muted });
            },
            cancellationToken);

    /// <summary>
    /// Reads output activity directly from OBS, never from the cache. Anything that cannot be
    /// confirmed is reported as <see cref="ObsActivity.Unverified"/>.
    /// </summary>
    public async Task<ObsActivity> GetActivityAsync(CancellationToken cancellationToken = default)
    {
        if (!_process.IsRunning())
        {
            return ObsActivity.NotRunning;
        }

        try
        {
            return await RunAsync(
                async () =>
                {
                    var outputs = ParseOutputs(await SendAsync(OutputRequests).ConfigureAwait(false));
                    if (outputs.Stream.Active || outputs.Stream.Reconnecting || IsRecent(_streamStartedAt))
                    {
                        return ObsActivity.Streaming;
                    }

                    if (outputs.Record.Active || IsRecent(_recordStartedAt))
                    {
                        return ObsActivity.Recording;
                    }

                    if (outputs.ReplayBufferActive == true)
                    {
                        return ObsActivity.ReplayBufferActive;
                    }

                    return outputs.VirtualCameraActive == true
                        ? ObsActivity.VirtualCameraActive
                        : ObsActivity.Idle;
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && IsConnectionFailure(ex))
        {
            return ObsActivity.Unverified;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await DropSessionAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Stable opaque id for a scene or input name, safe to use in a URL segment.</summary>
    public static string CreateId(string name) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..24];

    private static readonly ObsRequest[] OutputRequests =
    [
        new("GetStreamStatus"),
        new("GetRecordStatus"),
        new("GetReplayBufferStatus"),
        new("GetVirtualCamStatus"),
    ];

    private Task<ObsSnapshot> ActivateSceneAsync(Func<ObsScene, bool> match, CancellationToken cancellationToken) =>
        ExecuteAsync(
            state =>
            {
                var scene = state.Scenes.FirstOrDefault(match)
                    ?? throw new ObsOperationException("obs_scene_not_found", "That scene is no longer in OBS.");
                return scene.Id == state.CurrentSceneId
                    ? null
                    : new ObsRequest("SetCurrentProgramScene", new { sceneName = scene.Name });
            },
            cancellationToken);

    /// <summary>
    /// Runs one command against freshly read state. The command itself is sent at most once; only
    /// the read before it may reconnect.
    /// </summary>
    private Task<ObsSnapshot> ExecuteAsync(
        Func<ObsStudioState, ObsRequest?> createRequest,
        CancellationToken cancellationToken) =>
        RunAsync(
            async () =>
            {
                var before = await ReadSnapshotAsync().ConfigureAwait(false);
                if (before.State is null)
                {
                    throw Unavailable(before.Status);
                }

                var request = createRequest(before.State);
                if (request is null)
                {
                    return before;
                }

                _cached = null;
                try
                {
                    using var timeout = new CancellationTokenSource(OperationTimeout);
                    var responses = await _session!.SendAsync([request], timeout.Token).ConfigureAwait(false);
                    if (!responses[0].Success)
                    {
                        ForgetFailedStart(request);
                        throw new ObsOperationException(
                            "obs_request_failed",
                            "OBS refused the request. Check OBS on the PC.");
                    }
                }
                catch (Exception ex) when (IsConnectionFailure(ex))
                {
                    await DropSessionAsync().ConfigureAwait(false);
                    throw new ObsOperationException(
                        "obs_result_unknown",
                        "The connection to OBS was lost. Check its state before trying again.",
                        ex);
                }

                return await ReadSnapshotAsync().ConfigureAwait(false);
            },
            cancellationToken);

    private void ForgetFailedStart(ObsRequest request)
    {
        if (request.Type == "StartStream")
        {
            _streamStartedAt = null;
        }
        else if (request.Type == "StartRecord")
        {
            _recordStartedAt = null;
        }
    }

    private async Task<T> RunAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        // Only waiting is cancellable: a phone that disconnects must not abort a command half way.
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await operation().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<ObsSnapshot> ReadSnapshotAsync()
    {
        ObsSnapshot snapshot;
        try
        {
            snapshot = new ObsSnapshot(ObsConnectionStatus.Connected, await ReadStateAsync().ConfigureAwait(false));
        }
        catch (ObsAuthenticationException ex)
        {
            snapshot = new ObsSnapshot(
                ex.PasswordMissing ? ObsConnectionStatus.PasswordRequired : ObsConnectionStatus.AuthenticationFailed,
                null);
        }
        catch (Exception ex) when (IsConnectionFailure(ex))
        {
            snapshot = new ObsSnapshot(
                _process.IsRunning() ? ObsConnectionStatus.Unavailable : ObsConnectionStatus.NotRunning,
                null);
        }

        _cached = snapshot;
        _cachedAt = _time.GetUtcNow();
        return snapshot;
    }

    private async Task<ObsStudioState> ReadStateAsync()
    {
        var responses = await SendAsync(
            [.. OutputRequests, new("GetSceneList"), new("GetInputList")]).ConfigureAwait(false);
        var outputs = ParseOutputs(responses);
        if (outputs.Stream.Active)
        {
            _streamStartedAt = null;
        }

        if (outputs.Record.Active)
        {
            _recordStartedAt = null;
        }

        var sceneList = Require(responses[4]);
        // OBS lists scenes bottom-up; reverse them to match the order shown in its window.
        var scenes = sceneList.GetProperty("scenes").EnumerateArray()
            .Select(scene => scene.GetProperty("sceneName").GetString())
            .OfType<string>()
            .Reverse()
            .Select(name => new ObsScene(CreateId(name), name))
            .ToList();
        var current = sceneList.GetProperty("currentProgramSceneName").GetString();

        var inputs = await ReadAudioInputsAsync(Require(responses[5])).ConfigureAwait(false);

        return new ObsStudioState(current is null ? null : CreateId(current), scenes, inputs, outputs);
    }

    /// <summary>
    /// The inputs that have audio, each marked with whether the OBS audio mixer shows it now. GetInputMute
    /// alone is not enough: it succeeds for every source type that could carry audio, such as a window
    /// capture whose "Capture Audio" box is not ticked.
    /// </summary>
    private async Task<List<ObsAudioInput>> ReadAudioInputsAsync(JsonElement inputList)
    {
        var listed = inputList.GetProperty("inputs").EnumerateArray()
            .Select(input => (
                Name: input.GetProperty("inputName").GetString(),
                Toggle: AudioToggle(input)))
            .Where(input => input.Name is not null)
            .Take(MaxInputs)
            .ToList();

        var requests = new List<ObsRequest>();
        foreach (var (name, toggle) in listed)
        {
            requests.Add(new("GetInputMute", new { inputName = name }));
            requests.Add(new("GetSourceActive", new { sourceName = name }));
            requests.Add(new("GetSourcePrivateSettings", new { sourceName = name }));
            if (toggle is not null)
            {
                requests.Add(new("GetInputSettings", new { inputName = name }));
            }
        }

        var responses = await SendAsync(requests).ConfigureAwait(false);
        var inputs = new List<ObsAudioInput>();
        var next = 0;
        foreach (var (name, toggle) in listed)
        {
            var mute = responses[next++];
            var active = responses[next++];
            var privateSettings = responses[next++];
            var settings = toggle is null ? null : responses[next++];
            if (!mute.Success
                || (settings is not null && !IsTrue(Require(settings), "inputSettings", toggle!)))
            {
                continue;
            }

            // The private settings request is not part of the documented protocol, so it may fail.
            var hidden = privateSettings.Success && IsTrue(privateSettings.Data, "sourceSettings", "mixer_hidden");
            inputs.Add(new ObsAudioInput(
                CreateId(name!),
                name!,
                mute.Data.GetProperty("inputMuted").GetBoolean(),
                InMixer: !hidden && Require(active).GetProperty("videoActive").GetBoolean()));
        }

        return inputs;
    }

    /// <summary>The setting that switches audio on for source types where it is off by default.</summary>
    private static string? AudioToggle(JsonElement input) =>
        input.TryGetProperty("unversionedInputKind", out var kind)
            ? kind.GetString() switch
            {
                "window_capture" or "game_capture" => "capture_audio",
                "browser_source" => "reroute_audio",
                _ => null,
            }
            : null;

    private static bool IsTrue(JsonElement data, string container, string property) =>
        data.GetProperty(container).TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>Sends read-only requests, reconnecting once if a kept connection turned out to be dead.</summary>
    private async Task<IReadOnlyList<ObsResponse>> SendAsync(IReadOnlyList<ObsRequest> requests)
    {
        using var timeout = new CancellationTokenSource(OperationTimeout);
        for (var attempt = 0; ; attempt++)
        {
            var reused = _session is { IsOpen: true } && _sessionSettingsVersion == _settings.Version;
            try
            {
                if (!reused)
                {
                    await ConnectAsync(timeout.Token).ConfigureAwait(false);
                }

                return await _session!.SendAsync(requests, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsConnectionFailure(ex))
            {
                await DropSessionAsync().ConfigureAwait(false);
                if (!reused || attempt > 0 || timeout.IsCancellationRequested)
                {
                    throw;
                }
            }
        }
    }

    private async Task ConnectAsync(CancellationToken cancellationToken)
    {
        await DropSessionAsync().ConfigureAwait(false);

        // Do not hammer OBS with a password it already rejected while a phone keeps polling.
        var version = _settings.Version;
        if (_rejectedStatus is { } rejected
            && _rejectedVersion == version
            && _time.GetUtcNow() - _rejectedAt < AuthenticationRetryDelay)
        {
            throw new ObsAuthenticationException(rejected == ObsConnectionStatus.PasswordRequired);
        }

        // Connecting to a closed loopback port takes about two seconds on Windows; check first.
        if (!IsPortListening())
        {
            throw new WebSocketConnectionUnavailableException();
        }

        try
        {
            _session = await ObsWebSocketSession.ConnectAsync(
                new Uri($"ws://127.0.0.1:{_port}"),
                _settings.GetPassword(),
                cancellationToken).ConfigureAwait(false);
            _sessionSettingsVersion = version;
            _rejectedStatus = null;
        }
        catch (ObsAuthenticationException ex)
        {
            _rejectedStatus = ex.PasswordMissing
                ? ObsConnectionStatus.PasswordRequired
                : ObsConnectionStatus.AuthenticationFailed;
            _rejectedVersion = version;
            _rejectedAt = _time.GetUtcNow();
            throw;
        }
    }

    private bool IsPortListening() =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(endpoint =>
            endpoint.Port == _port
            && (endpoint.Address.Equals(IPAddress.Loopback)
                || endpoint.Address.Equals(IPAddress.Any)
                || endpoint.Address.Equals(IPAddress.IPv6Any)));

    private async Task DropSessionAsync()
    {
        var session = _session;
        _session = null;
        if (session is not null)
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }

    private bool IsRecent(DateTimeOffset? startedAt) =>
        startedAt is { } value && _time.GetUtcNow() - value < StartGracePeriod;

    private static ObsOutputs ParseOutputs(IReadOnlyList<ObsResponse> responses)
    {
        var stream = Require(responses[0]);
        var record = Require(responses[1]);
        return new ObsOutputs(
            new ObsStreamState(
                stream.GetProperty("outputActive").GetBoolean(),
                stream.GetProperty("outputReconnecting").GetBoolean(),
                ReadDuration(stream)),
            new ObsRecordState(
                record.GetProperty("outputActive").GetBoolean(),
                record.GetProperty("outputPaused").GetBoolean(),
                ReadDuration(record)),
            ParseOptionalOutput(responses[2]),
            ParseOptionalOutput(responses[3]));
    }

    private static long ReadDuration(JsonElement status) =>
        (long)status.GetProperty("outputDuration").GetDouble();

    /// <summary>
    /// Null means OBS says the feature does not exist right now, which is a verified "not active".
    /// Any other error leaves the state unverified.
    /// </summary>
    private static bool? ParseOptionalOutput(ObsResponse response) =>
        !response.Success && response.Code == StatusInvalidResourceState
            ? null
            : Require(response).GetProperty("outputActive").GetBoolean();

    private static JsonElement Require(ObsResponse response) =>
        response.Success ? response.Data : throw new InvalidDataException($"OBS returned status {response.Code}.");

    private static bool IsConnectionFailure(Exception exception) =>
        exception is System.Net.WebSockets.WebSocketException or OperationCanceledException or InvalidDataException
            or JsonException or KeyNotFoundException or InvalidOperationException or IOException
            or ObsAuthenticationException or HttpRequestException;

    private static ObsOperationException Unavailable(ObsConnectionStatus status) => status switch
    {
        ObsConnectionStatus.NotRunning =>
            new("obs_not_running", "OBS is not running."),
        ObsConnectionStatus.PasswordRequired =>
            new("obs_password_required", "Set the OBS WebSocket password in the Deckhand tray."),
        ObsConnectionStatus.AuthenticationFailed =>
            new("obs_authentication_failed", "OBS rejected the password saved in the Deckhand tray."),
        _ => new("obs_unavailable", "OBS did not answer. Check that its WebSocket server is enabled."),
    };

    private sealed class WebSocketConnectionUnavailableException()
        : IOException("Nothing is listening on the obs-websocket port.");
}
