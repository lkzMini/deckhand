using Deckhand.Core.Apps;
using Deckhand.Core.Audio;
using Deckhand.Core.Power;
using Deckhand.Core.Share;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Deckhand.Api;

/// <summary>Power, audio and sharing. Each route is one fixed operation.</summary>
internal static class PcEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/pc", (DeckhandServerOptions options) => RunAudioAsync(options, null));

        MapPower(group, "lock", PowerAction.Lock);
        MapPower(group, "sleep", PowerAction.Sleep);
        MapPower(group, "restart", PowerAction.Restart);
        MapPower(group, "shutdown", PowerAction.ShutDown);
        group.MapPost("/power/cancel", (DeckhandServerOptions options) =>
            options.Power.Cancel()
                ? RunAudioAsync(options, null)
                : Task.FromResult(DeckhandServer.Error(
                    StatusCodes.Status409Conflict,
                    "nothing_to_cancel",
                    "No power action is pending.")));

        group.MapPost("/audio/volume", (VolumeRequest? body, DeckhandServerOptions options) =>
            body?.Percent is { } percent and >= 0 and <= 100
                ? RunAudioAsync(options, audio => audio.SetVolume(percent))
                : Task.FromResult(DeckhandServer.Error(
                    StatusCodes.Status400BadRequest,
                    "invalid_volume",
                    "Volume must be between 0 and 100.")));
        MapAudio(group, "mute", audio => audio.SetOutputMuted(true));
        MapAudio(group, "unmute", audio => audio.SetOutputMuted(false));
        MapAudio(group, "microphone/mute", audio => audio.SetMicrophoneMuted(true));
        MapAudio(group, "microphone/unmute", audio => audio.SetMicrophoneMuted(false));
        MapAudio(group, "media/play-pause", audio => audio.PressMediaKey(MediaKey.PlayPause));
        MapAudio(group, "media/next", audio => audio.PressMediaKey(MediaKey.Next));
        MapAudio(group, "media/previous", audio => audio.PressMediaKey(MediaKey.Previous));
        MapAudio(group, "media/stop", audio => audio.PressMediaKey(MediaKey.Stop));

        group.MapPost("/share/link", (ShareLinkRequest? body, DeckhandServerOptions options) =>
            Share("opened", () => options.Share.OpenLink(body?.Url)));
        group.MapPost("/share/text", (ShareTextRequest? body, DeckhandServerOptions options) =>
            Share("copied", () => options.Share.CopyText(body?.Text)));
    }

    private static void MapPower(RouteGroupBuilder group, string name, PowerAction action) =>
        group.MapPost($"/power/{name}", async (
            ConfirmRequest? body,
            DeckhandServerOptions options,
            CancellationToken cancellationToken) =>
        {
            if (body is not { Confirm: true })
            {
                return DeckhandServer.ConfirmationRequired();
            }

            try
            {
                await options.Power.RequestAsync(action, cancellationToken);
                return await RunAudioAsync(options, null);
            }
            catch (ObsBusyException ex)
            {
                return DeckhandServer.ObsBusy(ex);
            }
            catch (PowerOperationException ex)
            {
                var status = ex.ErrorCode == "power_failed"
                    ? StatusCodes.Status500InternalServerError
                    : StatusCodes.Status409Conflict;
                return DeckhandServer.Error(status, ex.ErrorCode, ex.Message);
            }
        });

    private static void MapAudio(RouteGroupBuilder group, string route, Action<IAudioRuntime> action) =>
        group.MapPost($"/audio/{route}", (DeckhandServerOptions options) => RunAudioAsync(options, action));

    /// <summary>Runs an optional audio change and answers with the state of the whole PC screen.</summary>
    private static async Task<IResult> RunAudioAsync(DeckhandServerOptions options, Action<IAudioRuntime>? action)
    {
        AudioState audio;
        try
        {
            audio = await Task.Run(() =>
            {
                action?.Invoke(options.Audio);
                return ReadAudio(options.Audio, tolerant: action is null);
            });
        }
        catch (AudioDeviceMissingException)
        {
            return DeckhandServer.Error(
                StatusCodes.Status409Conflict,
                "audio_device_missing",
                "The PC has no such audio device.");
        }
        catch (Exception)
        {
            return DeckhandServer.Error(
                StatusCodes.Status500InternalServerError,
                "audio_failed",
                "Windows could not change the audio.");
        }

        var power = options.Power.GetState();
        var pending = power.Pending;
        return Results.Json(new PcResponse(
            new PowerResponse(
                pending is null
                    ? null
                    : new PendingPowerResponse(
                        Name(pending.Action),
                        Math.Max(0, (int)Math.Ceiling(
                            (pending.ExecuteAtUtc - options.TimeProvider.GetUtcNow()).TotalSeconds))),
                power.LastFailure is { } failure
                    ? new PowerFailureResponse(Name(failure.Action), failure.ErrorCode)
                    : null),
            new AudioResponse(
                audio.Output is { } output ? new OutputVolumeResponse(output.Percent, output.Muted) : null,
                audio.MicrophoneMuted is { } muted ? new MicrophoneResponse(muted) : null)));
    }

    /// <summary>A broken audio driver must not hide the power controls.</summary>
    private static AudioState ReadAudio(IAudioRuntime audio, bool tolerant)
    {
        try
        {
            return audio.GetState();
        }
        catch (Exception) when (tolerant)
        {
            return new AudioState(null, null);
        }
    }

    private static IResult Share(string outcome, Action action)
    {
        try
        {
            action();
            return Results.Json(new ShareResponse(outcome));
        }
        catch (ShareException ex)
        {
            var status = ex.ErrorCode == "share_failed"
                ? StatusCodes.Status500InternalServerError
                : StatusCodes.Status400BadRequest;
            return DeckhandServer.Error(status, ex.ErrorCode, ex.Message);
        }
    }

    private static string Name(PowerAction action) => action switch
    {
        PowerAction.Lock => "lock",
        PowerAction.Sleep => "sleep",
        PowerAction.Restart => "restart",
        _ => "shutdown",
    };
}
