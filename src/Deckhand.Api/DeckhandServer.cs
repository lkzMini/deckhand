using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Deckhand.Core.Pairing;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Deckhand.Api;

/// <summary>
/// Configures and hosts the agent's HTTPS API.
/// </summary>
public sealed class DeckhandServer : IAsyncDisposable
{
    private const int MaxRequestBodyBytes = 16 * 1024;

    private readonly WebApplication _app;

    private DeckhandServer(WebApplication app)
    {
        _app = app;
    }

    public static DeckhandServer Create(DeckhandServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Certificate);
        ArgumentNullException.ThrowIfNull(options.Devices);
        ArgumentNullException.ThrowIfNull(options.Pairing);
        ArgumentNullException.ThrowIfNull(options.RateLimiter);

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(DeckhandServer).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory,
        });

        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = MaxRequestBodyBytes;
            kestrel.ListenAnyIP(options.Port, listen =>
            {
                listen.Protocols = Microsoft.AspNetCore.Server.Kestrel.Core.HttpProtocols.Http1;
                listen.UseHttps(options.Certificate);
            });
        });

        builder.Services.Configure<JsonOptions>(json =>
        {
            json.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
            json.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
        });

        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(options.TimeProvider);
        builder.Services.AddSingleton(options.Devices);
        builder.Services.AddSingleton(options.Pairing);
        builder.Services.AddSingleton(options.RateLimiter);

        builder.Services
            .AddAuthentication(DeviceTokenAuthenticationHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, DeviceTokenAuthenticationHandler>(
                DeviceTokenAuthenticationHandler.SchemeName,
                _ => { });
        builder.Services.AddAuthorization();

        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapPost("/api/pair", HandlePair);
        app.MapGet("/api/status", HandleStatus).RequireAuthorization();

        return new DeckhandServer(app);
    }

    public Task StartAsync(CancellationToken cancellationToken = default) => _app.StartAsync(cancellationToken);

    public async Task StopAsync(TimeSpan timeout)
    {
        using var cancellation = new CancellationTokenSource(timeout);
        try
        {
            await _app.StopAsync(cancellation.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
    }

    private static IResult HandlePair(HttpContext context, PairRequest request, DeckhandServerOptions options)
    {
        var source = GetSourceKey(context.Connection.RemoteIpAddress);
        if (!options.RateLimiter.TryAcquire(source, out var retryAfter))
        {
            var seconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
            context.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
            return Results.Json(
                new ErrorResponse("rate_limited", "Too many pairing attempts. Try again later.", seconds),
                statusCode: StatusCodes.Status429TooManyRequests);
        }

        var outcome = options.Pairing.Pair(request.Code, request.DeviceName);
        if (outcome.Success && outcome.Token is not null && outcome.Device is not null)
        {
            return Results.Json(
                new PairResponse(outcome.Token, outcome.Device.Id, outcome.Device.Name),
                statusCode: StatusCodes.Status200OK);
        }

        if (outcome.Failure == PairingFailure.InvalidDeviceName)
        {
            return Results.Json(
                new ErrorResponse(
                    "invalid_device_name",
                    "Device name must be between 1 and 64 characters with no control characters."),
                statusCode: StatusCodes.Status400BadRequest);
        }

        // Do not reveal whether a code was wrong, expired, consumed, or invalidated.
        return Results.Json(
            new ErrorResponse("invalid_code", "Invalid or expired pairing code."),
            statusCode: StatusCodes.Status401Unauthorized);
    }

    private static IResult HandleStatus(HttpContext context, DeckhandServerOptions options)
    {
        var deviceId = context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? string.Empty;
        var deviceName = context.User.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value ?? string.Empty;

        return Results.Json(
            new StatusResponse(
                "ok",
                new AgentInfo(options.AgentName, options.Version),
                options.TimeProvider.GetUtcNow(),
                new DeviceSummary(deviceId, deviceName)),
            statusCode: StatusCodes.Status200OK);
    }

    private static string GetSourceKey(IPAddress? address)
    {
        if (address is null)
        {
            return "unknown";
        }

        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        return address.ToString();
    }
}
