namespace Deckhand.Core.Monitoring;

public enum AlertLevel
{
    Normal,
    Warning,
    Critical,
}

public enum TemperatureKind
{
    Cpu,
    Gpu,
    GpuHotSpot,
    GpuMemory,
    Storage,

    /// <summary>Board sensors are often unlabeled or not connected, so they are shown but never alert.</summary>
    Motherboard,
}

public sealed record TemperatureReading(string Name, TemperatureKind Kind, double Celsius);

/// <summary>Cumulative counters and current values that a normal user can read.</summary>
public sealed record SystemSample(
    long CpuIdleTicks,
    long CpuTotalTicks,
    long MemoryUsedBytes,
    long MemoryTotalBytes,
    long NetworkReceivedBytes,
    long NetworkSentBytes,
    IReadOnlyList<VolumeSample> Volumes);

/// <summary><see cref="IdleTicks"/> and <see cref="ClockTicks"/> share the same clock.</summary>
public sealed record VolumeSample(
    string Name,
    long UsedBytes,
    long TotalBytes,
    long ReadBytes,
    long WrittenBytes,
    long IdleTicks,
    long ClockTicks);

public sealed record GpuReading(string Name, double? LoadPercent, IReadOnlyList<TemperatureReading> Temperatures);

public enum WheaSeverity
{
    Error,
    Corrected,
    Information,
}

public sealed record WheaEvent(DateTimeOffset TimeUtc, int EventId, WheaSeverity Severity, string Description);

public interface ISystemSampler
{
    SystemSample Sample();
}

public interface IGpuReader
{
    /// <summary>Returns null when there is no supported GPU.</summary>
    GpuReading? Read();
}

public interface IWheaEventReader
{
    /// <summary>Returns the newest events first, no older than <paramref name="since"/>.</summary>
    IReadOnlyList<WheaEvent> Read(DateTimeOffset since, int maximum);
}

public enum SensorServiceStatus
{
    Connected,

    /// <summary>The service answers but the PawnIO driver it needs is missing.</summary>
    DriverMissing,
    NotRunning,
}

/// <summary>What the elevated sensor service reports. It has no inputs.</summary>
public sealed record SensorServiceSnapshot(bool DriverInstalled, IReadOnlyList<TemperatureReading> Temperatures);

public interface ISensorServiceClient
{
    /// <summary>Returns null when the service is not installed, not running or not trusted.</summary>
    Task<SensorServiceSnapshot?> ReadAsync(CancellationToken cancellationToken);
}

public sealed record VolumeStatus(
    string Name,
    long UsedBytes,
    long TotalBytes,
    double ActivePercent,
    long ReadBytesPerSecond,
    long WriteBytesPerSecond);

public sealed record TemperatureStatus(string Name, TemperatureKind Kind, double Celsius, AlertLevel Level);

/// <summary><see cref="Events"/> is null when the event log could not be read.</summary>
public sealed record WheaStatus(
    AlertLevel Level,
    int RecentErrors,
    int RecentCorrected,
    IReadOnlyList<WheaEvent>? Events);

public sealed record MonitorSnapshot(
    double CpuPercent,
    string? GpuName,
    double? GpuPercent,
    long MemoryUsedBytes,
    long MemoryTotalBytes,
    IReadOnlyList<VolumeStatus> Volumes,
    long NetworkReceivedBytesPerSecond,
    long NetworkSentBytesPerSecond,
    IReadOnlyList<TemperatureStatus> Temperatures,
    SensorServiceStatus SensorService,
    WheaStatus Whea,
    AlertLevel AlertLevel);

public static class TemperatureLimits
{
    /// <summary>
    /// Warning limits sit above normal gaming load; critical ones are near where parts throttle.
    /// </summary>
    public static AlertLevel Classify(TemperatureKind kind, double celsius)
    {
        var (warning, critical) = kind switch
        {
            TemperatureKind.Cpu or TemperatureKind.Gpu => (85.0, 95.0),
            TemperatureKind.GpuHotSpot => (95.0, 105.0),
            TemperatureKind.GpuMemory => (100.0, 108.0),
            TemperatureKind.Storage => (70.0, 80.0),
            _ => (double.PositiveInfinity, double.PositiveInfinity),
        };
        return celsius >= critical ? AlertLevel.Critical
            : celsius >= warning ? AlertLevel.Warning
            : AlertLevel.Normal;
    }

    /// <summary>Sensors that cannot be read report 0 or nonsense instead of failing.</summary>
    public static bool IsPlausible(double? celsius) => celsius is > 1 and < 125;
}
