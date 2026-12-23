using System.Buffers.Binary;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Deckhand.Core.Monitoring;

/// <summary>
/// One-way local channel from the elevated sensor service to the agent. A client connects and receives
/// one snapshot; the pipe is outbound only, so there is nothing a client could send.
/// </summary>
internal static class SensorPipe
{
    public const string Name = "Deckhand.Sensors.v1";
    public const int MaxMessageBytes = 64 * 1024;

    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };
}

[SupportedOSPlatform("windows")]
public sealed class SensorPipeServer
{
    private const int MaxInstances = 4;
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(2);

    private readonly string _pipeName;
    private readonly SecurityIdentifier _owner;
    private readonly SecurityIdentifier _reader;
    private readonly Func<SensorServiceSnapshot> _read;

    /// <param name="owner">Account the service runs as; the agent checks it.</param>
    /// <param name="reader">The only user allowed to connect.</param>
    public SensorPipeServer(
        SecurityIdentifier owner,
        SecurityIdentifier reader,
        Func<SensorServiceSnapshot> read,
        string? pipeName = null)
    {
        _owner = owner;
        _reader = reader;
        _read = read;
        _pipeName = pipeName ?? SensorPipe.Name;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        // Fails if another process already owns the name, instead of joining its pipe.
        var pipe = CreatePipe(PipeOptions.FirstPipeInstance);
        try
        {
            while (true)
            {
                var connected = true;
                try
                {
                    await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    // A client connected and left before the wait began; this instance is used up.
                    connected = false;
                }

                // Open the next instance before closing this one so the name is never free to take over.
                var next = CreatePipe(PipeOptions.None);
                try
                {
                    if (connected)
                    {
                        await SendSnapshotAsync(pipe, cancellationToken).ConfigureAwait(false);
                    }
                }
                finally
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                    pipe = next;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task SendSnapshotAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        try
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(_read(), SensorPipe.JsonOptions);
            var message = new byte[sizeof(int) + body.Length];
            BinaryPrimitives.WriteInt32LittleEndian(message, body.Length);
            body.CopyTo(message, sizeof(int));

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(WriteTimeout);
            await pipe.WriteAsync(message, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            // The client left or did not read in time.
        }
    }

    private NamedPipeServerStream CreatePipe(PipeOptions options)
    {
        var security = new PipeSecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.SetOwner(_owner);
        security.AddAccessRule(new PipeAccessRule(_owner, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            _reader,
            PipeAccessRights.Read | PipeAccessRights.Synchronize,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Deny));

        // The output buffer holds a whole message, so closing right after writing loses nothing.
        return NamedPipeServerStreamAcl.Create(
            _pipeName,
            PipeDirection.Out,
            MaxInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | options,
            inBufferSize: 0,
            outBufferSize: SensorPipe.MaxMessageBytes,
            security);
    }
}

[SupportedOSPlatform("windows")]
public sealed class SensorPipeClient : ISensorServiceClient
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(30);

    /// <summary>The first read makes the service open its sensors, which takes a few seconds.</summary>
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(4);

    private readonly SecurityIdentifier _expectedOwner;
    private readonly string _pipeName;

    public SensorPipeClient(SecurityIdentifier? expectedOwner = null, string? pipeName = null)
    {
        _expectedOwner = expectedOwner ?? new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        _pipeName = pipeName ?? SensorPipe.Name;
    }

    public async Task<SensorServiceSnapshot?> ReadAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Identification only: the other end can never act as this user.
            await using var pipe = new NamedPipeClientStream(
                ".",
                _pipeName,
                PipeDirection.In,
                PipeOptions.Asynchronous,
                TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(ConnectTimeout, cancellationToken).ConfigureAwait(false);

            // Only an elevated process can own an object as SYSTEM, so an impostor is recognized here.
            if (!_expectedOwner.Equals(pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier))))
            {
                return null;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ReadTimeout);
            var header = new byte[sizeof(int)];
            await pipe.ReadExactlyAsync(header, timeout.Token).ConfigureAwait(false);
            var length = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (length is <= 0 or > SensorPipe.MaxMessageBytes)
            {
                return null;
            }

            var body = new byte[length];
            await pipe.ReadExactlyAsync(body, timeout.Token).ConfigureAwait(false);
            return JsonSerializer.Deserialize<SensorServiceSnapshot>(body, SensorPipe.JsonOptions);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or JsonException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return null;
        }
    }
}
