using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Deckhand.Core.Apps;
using Deckhand.Core.Obs;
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
        ArgumentNullException.ThrowIfNull(options.Apps);
        ArgumentNullException.ThrowIfNull(options.Obs);
        ArgumentNullException.ThrowIfNull(options.Monitor);
        ArgumentNullException.ThrowIfNull(options.Power);
        ArgumentNullException.ThrowIfNull(options.Audio);
        ArgumentNullException.ThrowIfNull(options.Share);
        ArgumentNullException.ThrowIfNull(options.Winget);
        ArgumentNullException.ThrowIfNull(options.StreamMode);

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
        app.MapGet("/api/apps", HandleListApps).RequireAuthorization();
        app.MapGet("/api/apps/{id}/icon", HandleAppIcon).RequireAuthorization();
        app.MapPost("/api/apps/{id}/launch", HandleLaunchApp).RequireAuthorization();
        app.MapPost("/api/apps/{id}/close", HandleCloseApp).RequireAuthorization();
        app.MapPost("/api/apps/{id}/force-close", HandleForceCloseApp).RequireAuthorization();

        ObsEndpoints.Map(app.MapGroup("/api/obs").RequireAuthorization());

        MonitorEndpoints.Map(app.MapGroup("/api/monitor").RequireAuthorization());

        PcEndpoints.Map(app.MapGroup("/api").RequireAuthorization());

        WingetEndpoints.Map(app.MapGroup("/api/winget").RequireAuthorization());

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

    private static IResult HandleListApps(DeckhandServerOptions options)
    {
        var apps = options.Apps.GetApps()
            .Select(app => new AppSummaryResponse(
                app.Id,
                app.Name,
                app.Running,
                CloseBehaviorName(app.CloseBehavior),
                app.ForceCloseAllowed,
                app.Kind switch
                {
                    AppKind.Obs => "obs",
                    AppKind.Action => "action",
                    _ => "app",
                },
                options.Icons(app.Id)?.Version))
            .ToList();
        return Results.Json(new AppsResponse(apps), statusCode: StatusCodes.Status200OK);
    }

    /// <summary>Only ids of the local list reach the icon provider.</summary>
    private static IResult HandleAppIcon(string id, DeckhandServerOptions options) =>
        options.Apps.Find(id) is not null && options.Icons(id) is { } icon
            ? Results.Bytes(icon.Png, "image/png")
            : Error(StatusCodes.Status404NotFound, "app_not_found", "That app has no icon.");

    private static async Task<IResult> HandleLaunchApp(
        string id,
        DeckhandServerOptions options,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await options.Apps.LaunchAsync(id, cancellationToken);
            var outcome = result.Outcome switch
            {
                AppLaunchOutcome.Started => "started",
                AppLaunchOutcome.BroughtToFront => "broughtToFront",
                AppLaunchOutcome.AlreadyRunning => "alreadyRunning",
                _ => throw new InvalidOperationException("Unknown launch outcome."),
            };

            return Results.Json(
                new AppLaunchResponse(result.Id, result.Running, outcome),
                statusCode: StatusCodes.Status200OK);
        }
        catch (AppNotFoundException)
        {
            return AppNotFound();
        }
        catch (AppOperationException ex)
        {
            return AppOperationFailed(ex);
        }
    }

    private static async Task<IResult> HandleCloseApp(
        string id,
        DeckhandServerOptions options,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await options.Apps.CloseAsync(id, cancellationToken);
            var outcome = result.Outcome switch
            {
                AppCloseOutcome.Closed => "closed",
                AppCloseOutcome.RunningInTray => "runningInTray",
                AppCloseOutcome.StillRunning => "stillRunning",
                AppCloseOutcome.AlreadyStopped => "alreadyStopped",
                _ => throw new InvalidOperationException("Unknown close outcome."),
            };

            return Results.Json(
                new AppCloseResponse(result.Id, result.Running, outcome),
                statusCode: StatusCodes.Status200OK);
        }
        catch (ObsBusyException ex)
        {
            return ObsBusy(ex);
        }
        catch (AppNotFoundException)
        {
            return AppNotFound();
        }
        catch (AppOperationException ex)
        {
            return AppOperationFailed(ex);
        }
    }

    private static async Task<IResult> HandleForceCloseApp(
        string id,
        DeckhandServerOptions options,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await options.Apps.ForceCloseAsync(id, cancellationToken);
            var outcome = result.Outcome switch
            {
                AppForceCloseOutcome.ForceClosed => "forceClosed",
                AppForceCloseOutcome.AlreadyStopped => "alreadyStopped",
                _ => throw new InvalidOperationException("Unknown force-close outcome."),
            };

            return Results.Json(
                new AppForceCloseResponse(result.Id, result.Running, outcome),
                statusCode: StatusCodes.Status200OK);
        }
        catch (AppNotFoundException)
        {
            return AppNotFound();
        }
        catch (ForceCloseNotAllowedException)
        {
            return Results.Json(
                new ErrorResponse("force_close_not_allowed", "This app does not allow force close."),
                statusCode: StatusCodes.Status403Forbidden);
        }
        catch (AppOperationException ex)
        {
            return AppOperationFailed(ex);
        }
    }

    internal static IResult ObsBusy(ObsBusyException exception) =>
        Error(StatusCodes.Status409Conflict, exception.Activity.ErrorCode(), exception.Message);

    internal static IResult Error(int statusCode, string code, string message) =>
        Results.Json(new ErrorResponse(code, message), statusCode: statusCode);

    /// <summary>
    /// Disruptive actions need an explicit confirmation flag, so that a client which forgot to ask the
    /// user fails instead of acting.
    /// </summary>
    internal static IResult ConfirmationRequired() =>
        Error(
            StatusCodes.Status400BadRequest,
            "confirmation_required",
            "This action must be confirmed by the user.");

    private static IResult AppNotFound() =>
        Results.Json(
            new ErrorResponse("app_not_found", "The requested app is not in the allowlist."),
            statusCode: StatusCodes.Status404NotFound);

    private static IResult AppOperationFailed(AppOperationException exception) =>
        Results.Json(
            new ErrorResponse(exception.ErrorCode, exception.Message),
            statusCode: StatusCodes.Status500InternalServerError);

    private static string CloseBehaviorName(AppCloseBehavior behavior) => behavior switch
    {
        AppCloseBehavior.GracefulExit => "gracefulExit",
        AppCloseBehavior.MinimizeToTray => "minimizeToTray",
        AppCloseBehavior.GracefulOnly => "gracefulOnly",
        _ => throw new InvalidOperationException("Unknown close behavior."),
    };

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
