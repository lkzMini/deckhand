using Deckhand.Core.Apps;
using Deckhand.Core.Obs;
using Deckhand.Core.StreamMode;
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
            RunAsync(options, () => options.Obs.GetSnapshotAsync(cancellationToken)));

        group.MapPost("/record/start", (DeckhandServerOptions options, CancellationToken cancellationToken) =>
            RunAsync(options, () => options.Obs.StartRecordAsync(cancellationToken)));
        group.MapPost("/record/stop", (
            ConfirmRequest? body,
            DeckhandServerOptions options,
            CancellationToken cancellationToken) =>
            RunConfirmedAsync(options, body, () => options.Obs.StopRecordAsync(cancellationToken)));
        group.MapPost("/record/pause", (DeckhandServerOptions options, CancellationToken cancellationToken) =>
            RunAsync(options, () => options.Obs.PauseRecordAsync(cancellationToken)));
        group.MapPost("/record/resume", (DeckhandServerOptions options, CancellationToken cancellationToken) =>
            RunAsync(options, () => options.Obs.ResumeRecordAsync(cancellationToken)));

        group.MapPost("/stream/start", (
            ConfirmRequest? body,
            DeckhandServerOptions options,
            CancellationToken cancellationToken) =>
            RunConfirmedAsync(options, body, () => options.Obs.StartStreamAsync(cancellationToken)));
        group.MapPost("/stream/stop", (
            ConfirmRequest? body,
            DeckhandServerOptions options,
            CancellationToken cancellationToken) =>
            RunConfirmedAsync(options, body, () => options.Obs.StopStreamAsync(cancellationToken)));

        // Prepares OBS, a scene and apps chosen on the PC. It never starts the stream.
        group.MapPost("/stream-mode/start", StartStreamModeAsync);

        group.MapPost("/scenes/{id}/activate", (
            string id,
            DeckhandServerOptions options,
            CancellationToken cancellationToken) =>
            RunAsync(options, () => options.Obs.ActivateSceneAsync(id, cancellationToken)));
        group.MapPost("/inputs/{id}/mute", (
            string id,
            DeckhandServerOptions options,
            CancellationToken cancellationToken) =>
            RunAsync(options, () => options.Obs.SetInputMutedAsync(id, muted: true, cancellationToken)));
        group.MapPost("/inputs/{id}/unmute", (
            string id,
            DeckhandServerOptions options,
            CancellationToken cancellationToken) =>
            RunAsync(options, () => options.Obs.SetInputMutedAsync(id, muted: false, cancellationToken)));
    }

    private static async Task<IResult> StartStreamModeAsync(
        DeckhandServerOptions options,
        CancellationToken cancellationToken)
    {
        try
        {
            await options.StreamMode.StartAsync(cancellationToken);
        }
        catch (ObsBusyException ex)
        {
            return DeckhandServer.ObsBusy(ex);
        }
        catch (StreamModeException ex)
        {
            return DeckhandServer.Error(StatusCodes.Status409Conflict, ex.ErrorCode, ex.Message);
        }

        return await RunAsync(options, () => options.Obs.GetSnapshotAsync(cancellationToken));
    }

    private static Task<IResult> RunConfirmedAsync(
        DeckhandServerOptions options,
        ConfirmRequest? body,
        Func<Task<ObsSnapshot>> operation) =>
        body is { Confirm: true }
            ? RunAsync(options, operation)
            : Task.FromResult(DeckhandServer.ConfirmationRequired());

    private static async Task<IResult> RunAsync(
        DeckhandServerOptions options,
        Func<Task<ObsSnapshot>> operation)
    {
        try
        {
            return Results.Json(ToResponse(
                await operation(),
                options.StreamMode.GetState(),
                options.ObsDeck.Load()));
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

    private static ObsResponse ToResponse(ObsSnapshot snapshot, StreamModeState streamMode, ObsDeckLayout deck)
    {
        var connection = snapshot.Status switch
        {
            ObsConnectionStatus.Connected => "connected",
            ObsConnectionStatus.NotRunning => "notRunning",
            ObsConnectionStatus.PasswordRequired => "passwordRequired",
            ObsConnectionStatus.AuthenticationFailed => "authenticationFailed",
            _ => "unavailable",
        };
        var steps = new StreamModeResponse(
            streamMode.Configured,
            streamMode.Running,
            streamMode.Steps.Select(step => new StreamModeStepResponse(
                step.Name,
                step.Status switch
                {
                    StreamModeStepStatus.Pending => "pending",
                    StreamModeStepStatus.Running => "running",
                    StreamModeStepStatus.Done => "done",
                    _ => "failed",
                },
                step.ErrorCode)).ToList());
        if (snapshot.State is not { } state)
        {
            return new ObsResponse(connection, steps);
        }

        var outputs = state.Outputs;
        return new ObsResponse(
            connection,
            steps,
            new ObsStreamResponse(outputs.Stream.Active, outputs.Stream.Reconnecting, outputs.Stream.DurationMs),
            new ObsRecordResponse(outputs.Record.Active, outputs.Record.Paused, outputs.Record.DurationMs),
            outputs.ReplayBufferActive,
            outputs.VirtualCameraActive,
            state.CurrentSceneId,
            ObsDeckLayout.Arrange(state.Scenes, scene => scene.Name, deck.Scenes)
                .Select(entry => new ObsSceneResponse(entry.Item.Id, entry.Label ?? entry.Item.Name))
                .ToList(),
            ObsDeckLayout.Arrange(state.AudioInputs.Where(input => input.InMixer), input => input.Name, deck.Inputs)
                .Select(entry => new ObsInputResponse(entry.Item.Id, entry.Label ?? entry.Item.Name, entry.Item.Muted))
                .ToList(),
            ObsDeckLayout.Arrange(ObsDeckLayout.ActionIds, id => id, deck.Actions)
                .Select(entry => new ObsActionResponse(entry.Item, entry.Label))
                .ToList());
    }
}
