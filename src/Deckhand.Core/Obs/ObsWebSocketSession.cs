using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Deckhand.Core.Obs;

internal sealed class ObsAuthenticationException(bool passwordMissing)
    : Exception(passwordMissing ? "OBS requires a password." : "OBS rejected the password.")
{
    public bool PasswordMissing { get; } = passwordMissing;
}

internal sealed record ObsRequest(string Type, object? Data = null);

internal sealed record ObsResponse(bool Success, int Code, JsonElement Data);

/// <summary>
/// One authenticated obs-websocket 5.x connection. A receive loop runs for the lifetime of the
/// connection so that a closing OBS gets its close handshake answered and is not delayed.
/// </summary>
internal sealed class ObsWebSocketSession : IAsyncDisposable
{
    private const int RpcVersion = 1;
    private const int MaxMessageBytes = 4 * 1024 * 1024;
    private const int CloseAuthenticationFailed = 4009;
    private const int OpHello = 0;
    private const int OpIdentify = 1;
    private const int OpIdentified = 2;
    private const int OpRequestBatch = 8;
    private const int OpRequestBatchResponse = 9;

    private readonly ClientWebSocket _socket;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pending = new();
    private Task _receiveLoop = Task.CompletedTask;
    private volatile bool _closed;

    private ObsWebSocketSession(ClientWebSocket socket)
    {
        _socket = socket;
    }

    public bool IsOpen => !_closed && _socket.State == WebSocketState.Open;

    public static async Task<ObsWebSocketSession> ConnectAsync(
        Uri uri,
        string? password,
        CancellationToken cancellationToken)
    {
        var socket = new ClientWebSocket();
        socket.Options.AddSubProtocol("obswebsocket.json");
        socket.Options.Proxy = null;
        var session = new ObsWebSocketSession(socket);
        try
        {
            await socket.ConnectAsync(uri, cancellationToken).ConfigureAwait(false);
            await session.IdentifyAsync(password, cancellationToken).ConfigureAwait(false);
            session._receiveLoop = Task.Run(session.ReceiveLoopAsync, CancellationToken.None);
            return session;
        }
        catch
        {
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Computes the obs-websocket challenge response. The password itself is never sent.</summary>
    internal static string ComputeAuthentication(string password, string salt, string challenge)
    {
        var secret = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(password + salt)));
        return Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(secret + challenge)));
    }

    /// <summary>Runs requests in order in a single round trip; a failed request does not stop the rest.</summary>
    public async Task<IReadOnlyList<ObsResponse>> SendAsync(
        IReadOnlyList<ObsRequest> requests,
        CancellationToken cancellationToken)
    {
        if (requests.Count == 0)
        {
            return [];
        }

        var id = Guid.NewGuid().ToString("N");
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;
        try
        {
            if (!IsOpen)
            {
                throw new WebSocketException("The OBS connection is closed.");
            }

            await SendMessageAsync(
                OpRequestBatch,
                new
                {
                    requestId = id,
                    haltOnFailure = false,
                    executionType = 0,
                    requests = requests.Select(request => new
                    {
                        requestType = request.Type,
                        requestData = request.Data ?? new object(),
                    }),
                },
                cancellationToken).ConfigureAwait(false);

            var data = await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            var responses = data.GetProperty("results").EnumerateArray().Select(ParseResponse).ToList();
            if (responses.Count != requests.Count)
            {
                throw new InvalidDataException("OBS returned an unexpected number of results.");
            }

            return responses;
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _closed = true;
        if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException
                or InvalidOperationException or IOException)
            {
            }
        }

        await _lifetime.CancelAsync().ConfigureAwait(false);
        await _receiveLoop.ConfigureAwait(false);
        _socket.Dispose();
        _lifetime.Dispose();
    }

    private static ObsResponse ParseResponse(JsonElement result)
    {
        var status = result.GetProperty("requestStatus");
        var data = result.TryGetProperty("responseData", out var value) ? value : default;
        return new ObsResponse(
            status.GetProperty("result").GetBoolean(),
            status.GetProperty("code").GetInt32(),
            data);
    }

    private async Task IdentifyAsync(string? password, CancellationToken cancellationToken)
    {
        var hello = await ReceiveMessageAsync(cancellationToken).ConfigureAwait(false);
        if (hello is not { } helloMessage || helloMessage.GetProperty("op").GetInt32() != OpHello)
        {
            throw new InvalidDataException("The server did not greet as obs-websocket 5.x.");
        }

        string? authentication = null;
        if (helloMessage.GetProperty("d").TryGetProperty("authentication", out var challenge))
        {
            if (string.IsNullOrEmpty(password))
            {
                throw new ObsAuthenticationException(passwordMissing: true);
            }

            authentication = ComputeAuthentication(
                password,
                challenge.GetProperty("salt").GetString() ?? string.Empty,
                challenge.GetProperty("challenge").GetString() ?? string.Empty);
        }

        object identify = authentication is null
            ? new { rpcVersion = RpcVersion, eventSubscriptions = 0 }
            : new { rpcVersion = RpcVersion, authentication, eventSubscriptions = 0 };
        await SendMessageAsync(OpIdentify, identify, cancellationToken).ConfigureAwait(false);

        var identified = await ReceiveMessageAsync(cancellationToken).ConfigureAwait(false);
        if (identified is null)
        {
            if ((int?)_socket.CloseStatus == CloseAuthenticationFailed)
            {
                throw new ObsAuthenticationException(passwordMissing: false);
            }

            throw new WebSocketException("OBS closed the connection during identification.");
        }

        if (identified.Value.GetProperty("op").GetInt32() != OpIdentified)
        {
            throw new InvalidDataException("OBS did not accept the identification.");
        }
    }

    private async Task SendMessageAsync(int op, object data, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { op, d = data });
        await _sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await _socket.SendAsync(payload, WebSocketMessageType.Text, endOfMessage: true, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    private async Task ReceiveLoopAsync()
    {
        Exception failure = new WebSocketException("The OBS connection was closed.");
        try
        {
            while (await ReceiveMessageAsync(_lifetime.Token).ConfigureAwait(false) is { } message)
            {
                if (message.GetProperty("op").GetInt32() != OpRequestBatchResponse)
                {
                    continue;
                }

                var data = message.GetProperty("d");
                if (data.GetProperty("requestId").GetString() is { } id
                    && _pending.TryRemove(id, out var completion))
                {
                    completion.TrySetResult(data);
                }
            }

            _closed = true;
            if (_socket.State == WebSocketState.CloseReceived)
            {
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, _lifetime.Token)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            failure = ex;
        }
        finally
        {
            _closed = true;
            foreach (var id in _pending.Keys)
            {
                if (_pending.TryRemove(id, out var completion))
                {
                    completion.TrySetException(new WebSocketException("The OBS connection was lost.", failure));
                }
            }
        }
    }

    /// <summary>Reads one JSON message, or returns null when OBS starts closing the connection.</summary>
    private async Task<JsonElement?> ReceiveMessageAsync(CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        while (true)
        {
            var result = await _socket.ReceiveAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            if (buffer.Length + result.Count > MaxMessageBytes)
            {
                throw new InvalidDataException("OBS sent a message that is too large.");
            }

            buffer.Write(chunk, 0, result.Count);
            if (result.EndOfMessage)
            {
                break;
            }
        }

        buffer.Position = 0;
        using var document = await JsonDocument.ParseAsync(buffer, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return document.RootElement.Clone();
    }
}
