using Deckhand.Core.Obs;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Deckhand.Api;

/// <summary>
/// The OBS deck endpoints. Each route maps to one fixed operation; nothing is proxied to OBS.
/// </summary>
internal static class ObsEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("", (DeckhandServerOptions options, CancellationToken cancellationToken) =>
            RunAsync(() => options.Obs.GetSnapshotAsync(cancellationToken)));

        group.MapPost("/record/start", (DeckhandServerOptions options, CancellationToken cancellationToken) =>
            RunAsync(() => options.Obs.StartRecordAsync(cancellationToken)));
        group.MapPost("/record/stop", (
            ConfirmRequest? body,
            DeckhandServerOptions options,
            CancellationToken cancellationToken) =>
            RunConfirmedAsync(body, () => options.Obs.StopRecordAsync(cancellationToken)));
        group.MapPost("/record/pause", (DeckhandServerOptions options, CancellationToken cancellationToken) =>
            RunAsync(() => options.Obs.PauseRecordAsync(cancellationToken)));
        group.MapPost("/record/resume", (DeckhandServerOptions options, CancellationToken cancellationToken) =>
            RunAsync(() => options.Obs.ResumeRecordAsync(cancellationToken)));

        group.MapPost("/stream/start", (
            ConfirmRequest? body,
            DeckhandServerOptions options,
            CancellationToken cancellationToken) =>
            RunConfirmedAsync(body, () => options.Obs.StartStreamAsync(cancellationToken)));
        group.MapPost("/stream/stop", (
            ConfirmRequest? body,
            DeckhandServerOptions options,
            CancellationToken cancellationToken) =>
            RunConfirmedAsync(body, () => options.Obs.StopStreamAsync(cancellationToken)));

        group.MapPost("/scenes/{id}/activate", (
            string id,
            DeckhandServerOptions options,
            CancellationToken cancellationToken) =>
            RunAsync(() => options.Obs.ActivateSceneAsync(id, cancellationToken)));
        group.MapPost("/inputs/{id}/mute", (
            string id,
            DeckhandServerOptions options,
            CancellationToken cancellationToken) =>
            RunAsync(() => options.Obs.SetInputMutedAsync(id, muted: true, cancellationToken)));
        group.MapPost("/inputs/{id}/unmute", (
            string id,
            DeckhandServerOptions options,
            CancellationToken cancellationToken) =>
            RunAsync(() => options.Obs.SetInputMutedAsync(id, muted: false, cancellationToken)));
    }

    private static Task<IResult> RunConfirmedAsync(ConfirmRequest? body, Func<Task<ObsSnapshot>> operation) =>
        body is { Confirm: true }
            ? RunAsync(operation)
            : Task.FromResult(DeckhandServer.ConfirmationRequired());

    private static async Task<IResult> RunAsync(Func<Task<ObsSnapshot>> operation)
    {
        try
        {
            return Results.Json(ToResponse(await operation()));
        }
        catch (ObsOperationException ex)
        {
            var status = ex.ErrorCode switch
            {
                "obs_scene_not_found" or "obs_input_not_found" => StatusCodes.Status404NotFound,
                "obs_not_recording" or "obs_request_failed" => StatusCodes.Status409Conflict,
                _ => StatusCodes.Status503ServiceUnavailable,
            };
            return DeckhandServer.Error(status, ex.ErrorCode, ex.Message);
        }
    }

    private static ObsResponse ToResponse(ObsSnapshot snapshot)
    {
        var connection = snapshot.Status switch
        {
            ObsConnectionStatus.Connected => "connected",
            ObsConnectionStatus.NotRunning => "notRunning",
            ObsConnectionStatus.PasswordRequired => "passwordRequired",
            ObsConnectionStatus.AuthenticationFailed => "authenticationFailed",
            _ => "unavailable",
        };
        if (snapshot.State is not { } state)
        {
            return new ObsResponse(connection);
        }

        var outputs = state.Outputs;
        return new ObsResponse(
            connection,
            new ObsStreamResponse(outputs.Stream.Active, outputs.Stream.Reconnecting, outputs.Stream.DurationMs),
            new ObsRecordResponse(outputs.Record.Active, outputs.Record.Paused, outputs.Record.DurationMs),
            outputs.ReplayBufferActive,
            outputs.VirtualCameraActive,
            state.CurrentSceneId,
            state.Scenes.Select(scene => new ObsSceneResponse(scene.Id, scene.Name)).ToList(),
            state.AudioInputs.Select(input => new ObsInputResponse(input.Id, input.Name, input.Muted)).ToList());
    }
}
