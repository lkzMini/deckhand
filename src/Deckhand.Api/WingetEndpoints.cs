using Deckhand.Core.Winget;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Deckhand.Api;

/// <summary>Pending app upgrades. Clients can only pick ids from the list the PC produced.</summary>
internal static class WingetEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("", (DeckhandServerOptions options) => Run(options.Winget.GetState));
        group.MapPost("/scan", (DeckhandServerOptions options) => Run(options.Winget.StartScan));
        group.MapPost("/upgrade", (WingetUpgradeRequest? body, DeckhandServerOptions options) =>
            body is { Confirm: true }
                ? Run(() => options.Winget.StartUpgrade(body.Ids ?? [], body.ConfirmAll))
                : DeckhandServer.ConfirmationRequired());
        group.MapPost("/cancel", (DeckhandServerOptions options) => Run(options.Winget.CancelRemaining));
    }

    private static IResult Run(Func<WingetState> operation)
    {
        try
        {
            return Results.Json(ToResponse(operation()));
        }
        catch (WingetException ex)
        {
            var status = ex.ErrorCode == "confirm_all_required"
                ? StatusCodes.Status400BadRequest
                : StatusCodes.Status409Conflict;
            return DeckhandServer.Error(status, ex.ErrorCode, ex.Message);
        }
    }

    private static WingetResponse ToResponse(WingetState state) => new(
        state.Phase switch
        {
            WingetPhase.Scanning => "scanning",
            WingetPhase.Upgrading => "upgrading",
            _ => "idle",
        },
        state.ScannedAtUtc,
        state.ScanErrorCode,
        state.Cancelling,
        state.Items.Select(item => new WingetItemResponse(
            item.Package.Id,
            item.Package.Name,
            item.Package.InstalledVersion,
            item.Package.AvailableVersion,
            item.Status switch
            {
                WingetItemStatus.Queued => "queued",
                WingetItemStatus.Upgrading => "upgrading",
                WingetItemStatus.Done => "done",
                WingetItemStatus.RestartRequired => "restartRequired",
                WingetItemStatus.Failed => "failed",
                WingetItemStatus.Cancelled => "cancelled",
                _ => "available",
            },
            item.ErrorCode)).ToList());
}
