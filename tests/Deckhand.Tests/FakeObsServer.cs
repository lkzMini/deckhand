using System.Net;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Deckhand.Core.Obs;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace Deckhand.Tests;

/// <summary>
/// Minimal obs-websocket 5.x server on loopback. It speaks the real protocol, so the client code under
/// test is the same code that talks to OBS, but no OBS is involved.
/// </summary>
internal sealed class FakeObsServer : IAsyncDisposable
{
    private const string Salt = "test-salt";
    private const string Challenge = "test-challenge";

    private readonly WebApplication _app;
    private readonly object _gate = new();
    private readonly List<WebSocket> _sockets = [];

    private FakeObsServer(WebApplication app, int port)
    {
        _app = app;
        Port = port;
    }

    public int Port { get; }

    public string? Password { get; set; }

    public int ConnectionCount { get; private set; }

    /// <summary>Request types that change something, in the order received.</summary>
    public List<string> Commands { get; } = [];

    public HashSet<string> FailingRequests { get; } = [];

    public bool StreamActive { get; set; }

    /// <summary>When false, a started stream stays in the connecting phase and reports inactive.</summary>
    public bool StreamConnects { get; set; } = true;

    public bool RecordActive { get; set; }

    public bool RecordPaused { get; set; }

    public bool? ReplayBufferActive { get; set; }

    public bool? VirtualCameraActive { get; set; } = false;

    /// <summary>Bottom-up, like OBS reports them.</summary>
    public List<string> Scenes { get; } = ["Ending", "Game", "Starting soon"];

    public string CurrentScene { get; set; } = "Game";

    public Dictionary<string, bool> AudioInputs { get; } = new() { ["Mic/Aux"] = false, ["Desktop Audio"] = true };

    public List<string> VideoInputs { get; } = ["Webcam"];

    /// <summary>Source types by input name; unlisted inputs are plain WASAPI captures.</summary>
    public Dictionary<string, string> InputKinds { get; } = [];

    /// <summary>Settings that differ from the source type's defaults, as OBS reports them.</summary>
    public Dictionary<string, Dictionary<string, object>> InputSettings { get; } = [];

    /// <summary>Sources that are not part of the program output.</summary>
    public HashSet<string> InactiveSources { get; } = [];

    public HashSet<string> HiddenInMixer { get; } = [];

    public static async Task<FakeObsServer> StartAsync(int? port = null)
    {
        var actualPort = port ?? ApiTestHost.GetFreeTcpPort();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, actualPort));
        var app = builder.Build();
        var server = new FakeObsServer(app, actualPort);
        app.UseWebSockets();
        app.Run(async context =>
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync("obswebsocket.json");
            await server.HandleAsync(socket);
        });
        await app.StartAsync();
        return server;
    }

    /// <summary>Cuts every open connection without a close handshake.</summary>
    public void DropConnections()
    {
        lock (_gate)
        {
            _sockets.ForEach(socket => socket.Abort());
            _sockets.Clear();
        }
    }

    public async ValueTask DisposeAsync()
    {
        DropConnections();
        await _app.StopAsync(new CancellationTokenSource(TimeSpan.FromSeconds(2)).Token);
        await _app.DisposeAsync();
    }

    private static async Task SendAsync(WebSocket socket, int op, object data) =>
        await socket.SendAsync(
            JsonSerializer.SerializeToUtf8Bytes(new { op, d = data }),
            WebSocketMessageType.Text,
            endOfMessage: true,
            CancellationToken.None);

    private static async Task<JsonNode?> ReceiveAsync(WebSocket socket)
    {
        var buffer = new byte[256 * 1024];
        var length = 0;
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(length), CancellationToken.None);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            length += result.Count;
            if (result.EndOfMessage)
            {
                return JsonNode.Parse(buffer.AsSpan(0, length));
            }
        }
    }

    private async Task HandleAsync(WebSocket socket)
    {
        lock (_gate)
        {
            ConnectionCount++;
            _sockets.Add(socket);
        }

        try
        {
            object hello = Password is null
                ? new { obsWebSocketVersion = "5.6.0", rpcVersion = 1 }
                : new
                {
                    obsWebSocketVersion = "5.6.0",
                    rpcVersion = 1,
                    authentication = new { challenge = Challenge, salt = Salt },
                };
            await SendAsync(socket, 0, hello);
            var identify = await ReceiveAsync(socket);
            if (Password is not null
                && (string?)identify?["d"]?["authentication"]
                    != ObsWebSocketSession.ComputeAuthentication(Password, Salt, Challenge))
            {
                await socket.CloseAsync((WebSocketCloseStatus)4009, "Authentication failed.", CancellationToken.None);
                return;
            }

            await SendAsync(socket, 2, new { negotiatedRpcVersion = 1 });
            while (await ReceiveAsync(socket) is { } message)
            {
                object[] results;
                lock (_gate)
                {
                    results = message["d"]!["requests"]!.AsArray().Select(request => Respond(request!)).ToArray();
                }

                await SendAsync(socket, 9, new { requestId = (string?)message["d"]!["requestId"], results });
            }

            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or InvalidOperationException
            or IOException or Microsoft.AspNetCore.Connections.ConnectionAbortedException)
        {
        }
    }

    private object Respond(JsonNode request)
    {
        var type = (string)request["requestType"]!;
        var data = request["requestData"];
        if (!type.StartsWith("Get", StringComparison.Ordinal))
        {
            Commands.Add(type);
        }

        if (FailingRequests.Contains(type))
        {
            return Result(type, 702, null);
        }

        switch (type)
        {
            case "GetStreamStatus":
                return Result(type, 100, new { outputActive = StreamActive, outputReconnecting = false, outputDuration = 1500 });
            case "GetRecordStatus":
                return Result(type, 100, new { outputActive = RecordActive, outputPaused = RecordPaused, outputDuration = 2500 });
            case "GetReplayBufferStatus":
                return Optional(type, ReplayBufferActive);
            case "GetVirtualCamStatus":
                return Optional(type, VirtualCameraActive);
            case "GetSceneList":
                return Result(type, 100, new
                {
                    currentProgramSceneName = CurrentScene,
                    scenes = Scenes.Select((name, index) => new { sceneIndex = index, sceneName = name }),
                });
            case "GetInputList":
                return Result(type, 100, new
                {
                    inputs = AudioInputs.Keys.Concat(VideoInputs).Select(name => new
                    {
                        inputName = name,
                        unversionedInputKind = InputKinds.GetValueOrDefault(name, "wasapi_input_capture"),
                    }),
                });
            case "GetInputMute":
                return AudioInputs.TryGetValue((string)data!["inputName"]!, out var muted)
                    ? Result(type, 100, new { inputMuted = muted })
                    : Result(type, 604, null);
            case "GetSourceActive":
                return Result(type, 100, new { videoActive = !InactiveSources.Contains((string)data!["sourceName"]!) });
            case "GetSourcePrivateSettings":
                return Result(type, 100, new
                {
                    sourceSettings = HiddenInMixer.Contains((string)data!["sourceName"]!)
                        ? new Dictionary<string, object> { ["mixer_hidden"] = true }
                        : [],
                });
            case "GetInputSettings":
                return Result(type, 100, new
                {
                    inputSettings = InputSettings.GetValueOrDefault((string)data!["inputName"]!) ?? [],
                });
            case "SetInputMute":
                AudioInputs[(string)data!["inputName"]!] = (bool)data["inputMuted"]!;
                break;
            case "SetCurrentProgramScene":
                CurrentScene = (string)data!["sceneName"]!;
                break;
            case "StartStream":
                StreamActive = StreamConnects;
                break;
            case "StopStream":
                StreamActive = false;
                break;
            case "StartRecord":
                RecordActive = true;
                break;
            case "StopRecord":
                RecordActive = RecordPaused = false;
                break;
            case "PauseRecord":
                RecordPaused = true;
                break;
            case "ResumeRecord":
                RecordPaused = false;
                break;
            default:
                return Result(type, 204, null);
        }

        return Result(type, 100, null);
    }

    private static object Optional(string type, bool? active) =>
        active is { } value ? Result(type, 100, new { outputActive = value }) : Result(type, 604, null);

    private static object Result(string type, int code, object? data) => new
    {
        requestType = type,
        requestStatus = new { result = code == 100, code },
        responseData = data,
    };
}
