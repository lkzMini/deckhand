using Deckhand.Core.Monitoring;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Deckhand.Api;

/// <summary>Read-only PC health.</summary>
internal static class MonitorEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        group.MapGet("", async (DeckhandServerOptions options, CancellationToken cancellationToken) =>
            Results.Json(ToResponse(await options.Monitor.GetSnapshotAsync(cancellationToken))));
    }

    private static MonitorResponse ToResponse(MonitorSnapshot snapshot) => new(
        Name(snapshot.AlertLevel),
        new CpuResponse(snapshot.CpuPercent),
        snapshot.GpuName is { } gpu ? new GpuResponse(gpu, snapshot.GpuPercent) : null,
        new MemoryResponse(snapshot.MemoryUsedBytes, snapshot.MemoryTotalBytes),
        snapshot.Volumes.Select(volume => new DiskResponse(
            volume.Name,
            volume.UsedBytes,
            volume.TotalBytes,
            volume.ActivePercent,
            volume.ReadBytesPerSecond,
            volume.WriteBytesPerSecond)).ToList(),
        new NetworkResponse(snapshot.NetworkReceivedBytesPerSecond, snapshot.NetworkSentBytesPerSecond),
        snapshot.Temperatures.Select(reading => new TemperatureResponse(
            reading.Name,
            reading.Kind switch
            {
                TemperatureKind.Cpu => "cpu",
                TemperatureKind.Storage => "storage",
                TemperatureKind.Motherboard => "motherboard",
                _ => "gpu",
            },
            reading.Celsius,
            Name(reading.Level))).ToList(),
        snapshot.SensorService switch
        {
            SensorServiceStatus.Connected => "connected",
            SensorServiceStatus.DriverMissing => "driverMissing",
            _ => "notRunning",
        },
        new WheaResponse(
            snapshot.Whea.Events is not null,
            Name(snapshot.Whea.Level),
            snapshot.Whea.RecentErrors,
            snapshot.Whea.RecentCorrected,
            (snapshot.Whea.Events ?? []).Select(item => new WheaEventResponse(
                item.TimeUtc,
                item.EventId,
                item.Severity switch
                {
                    WheaSeverity.Error => "error",
                    WheaSeverity.Corrected => "corrected",
                    _ => "information",
                },
                item.Description)).ToList()));

    private static string Name(AlertLevel level) => level switch
    {
        AlertLevel.Critical => "critical",
        AlertLevel.Warning => "warning",
        _ => "normal",
    };
}
