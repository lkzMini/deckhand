using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Deckhand.Core.Control;

/// <summary>Failure of a control operation, with a code the window can explain.</summary>
public sealed class ControlException(string errorCode, string? detail = null) : Exception(detail ?? errorCode)
{
    public string ErrorCode { get; } = errorCode;
}

/// <summary>Framing shared by both ends: a 4-byte little-endian length followed by UTF-8 JSON.</summary>
internal static class ControlWire
{
    public const int MaxMessageBytes = 8 * 1024 * 1024;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public sealed record Request(string Op, JsonElement? Data);

    public sealed record Response(string? Error, string? Detail, JsonElement? Data);

    public static async Task WriteAsync<T>(Stream stream, T message, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is <= 0 or > MaxMessageBytes)
        {
            throw new InvalidDataException("Invalid control message length.");
        }

        var body = new byte[length];
        await stream.ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(body, Json) ?? throw new InvalidDataException("Empty control message.");
    }
}

/// <summary>
/// Serves the control channel on a named pipe that only the current Windows user can open. Network logons
/// are denied.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ControlServer(
    Func<string, JsonElement?, CancellationToken, Task<object?>> handle,
    string? pipeName = null) : IAsyncDisposable
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    private readonly CancellationTokenSource _stop = new();
    private readonly string _pipeName = pipeName ?? DefaultPipeName;
    private Task _loop = Task.CompletedTask;

    public static string DefaultPipeName => $"Deckhand.Control.{WindowsIdentity.GetCurrent().User?.Value}";

    public void Start()
    {
        // Created here so that a name already taken by someone else fails loudly at startup.
        var first = Create(PipeOptions.FirstPipeInstance);
        _loop = Task.Run(() => AcceptAsync(first));
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        await _loop.ConfigureAwait(false);
        _stop.Dispose();
    }

    private async Task AcceptAsync(NamedPipeServerStream pipe)
    {
        while (true)
        {
            try
            {
                await pipe.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                return;
            }
            catch (IOException)
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                pipe = Create(PipeOptions.None);
                continue;
            }

            var connected = pipe;
            pipe = Create(PipeOptions.None);
            _ = Task.Run(() => ServeAsync(connected));
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        await using var owned = pipe.ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            timeout.CancelAfter(RequestTimeout);
            var request = await ControlWire.ReadAsync<ControlWire.Request>(pipe, timeout.Token).ConfigureAwait(false);
            ControlWire.Response response;
            try
            {
                var result = await handle(request.Op, request.Data, timeout.Token).ConfigureAwait(false);
                response = new ControlWire.Response(
                    null,
                    null,
                    result is null ? null : JsonSerializer.SerializeToElement(result, result.GetType(), ControlWire.Json));
            }
            catch (ControlException ex)
            {
                response = new ControlWire.Response(ex.ErrorCode, ex.Message, null);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The peer is this user's own window, so the message may help to fix the problem.
                response = new ControlWire.Response("failed", ex.Message, null);
            }

            await ControlWire.WriteAsync(pipe, response, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or JsonException
            or InvalidDataException or ObjectDisposedException)
        {
        }
    }

    private NamedPipeServerStream Create(PipeOptions options)
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            WindowsIdentity.GetCurrent().User!,
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Deny));
        return NamedPipeServerStreamAcl.Create(
            _pipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | options,
            inBufferSize: 0,
            outBufferSize: 0,
            security);
    }
}

/// <summary>Sends one request per connection to the agent.</summary>
[SupportedOSPlatform("windows")]
public sealed class ControlClient(string? pipeName = null)
{
    private readonly string _pipeName = pipeName ?? ControlServer.DefaultPipeName;

    public async Task<T> SendAsync<T>(string op, object? data = null, CancellationToken cancellationToken = default)
    {
        var response = await RoundTripAsync(op, data, cancellationToken).ConfigureAwait(false);
        return response.Data is { } element && element.Deserialize<T>(ControlWire.Json) is { } value
            ? value
            : throw new ControlException("failed", "The agent sent an empty answer.");
    }

    public async Task SendAsync(string op, object? data = null, CancellationToken cancellationToken = default) =>
        await RoundTripAsync(op, data, cancellationToken).ConfigureAwait(false);

    private async Task<ControlWire.Response> RoundTripAsync(string op, object? data, CancellationToken cancellationToken)
    {
        ControlWire.Response response;
        try
        {
            // CurrentUserOnly also rejects a pipe that another account created under the same name.
            await using var pipe = new NamedPipeClientStream(
                ".",
                _pipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
            var element = data is null
                ? (JsonElement?)null
                : JsonSerializer.SerializeToElement(data, data.GetType(), ControlWire.Json);
            await ControlWire.WriteAsync(pipe, new ControlWire.Request(op, element), cancellationToken)
                .ConfigureAwait(false);
            response = await ControlWire.ReadAsync<ControlWire.Response>(pipe, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException
            or InvalidDataException or JsonException)
        {
            throw new ControlException("agent_unreachable", ex.Message);
        }

        return response.Error is null ? response : throw new ControlException(response.Error, response.Detail);
    }
}
