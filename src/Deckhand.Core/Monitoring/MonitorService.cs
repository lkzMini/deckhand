namespace Deckhand.Core.Monitoring;

/// <summary>
/// Reads PC health on demand. There is no background sampling: rates come from the difference with
/// the previous request, or from a short pair of samples when there is no recent one.
/// </summary>
public sealed class MonitorService
{
    public const int MaxWheaEvents = 20;

    private static readonly TimeSpan SnapshotLifetime = TimeSpan.FromMilliseconds(900);
    private static readonly TimeSpan MaxRateWindow = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan FirstSampleDelay = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan WheaLifetime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan WheaHistory = TimeSpan.FromDays(30);
    private static readonly TimeSpan WheaAlertWindow = TimeSpan.FromDays(7);

    private readonly ISystemSampler _sampler;
    private readonly IGpuReader _gpu;
    private readonly IWheaEventReader _whea;
    private readonly ISensorServiceClient _sensors;
    private readonly TimeProvider _time;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private (SystemSample Sample, DateTimeOffset At)? _previous;
    private (MonitorSnapshot Snapshot, DateTimeOffset At)? _cached;
    private (IReadOnlyList<WheaEvent>? Events, DateTimeOffset At)? _wheaCache;

    public MonitorService(
        ISystemSampler sampler,
        IGpuReader gpu,
        IWheaEventReader whea,
        ISensorServiceClient sensors,
        TimeProvider timeProvider,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(sampler);
        ArgumentNullException.ThrowIfNull(gpu);
        ArgumentNullException.ThrowIfNull(whea);
        ArgumentNullException.ThrowIfNull(sensors);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _sampler = sampler;
        _gpu = gpu;
        _whea = whea;
        _sensors = sensors;
        _time = timeProvider;
        _delay = delay ?? Task.Delay;
    }

    public async Task<MonitorSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_cached is { } cached && _time.GetUtcNow() - cached.At < SnapshotLifetime)
            {
                return cached.Snapshot;
            }

            var snapshot = await ReadAsync(cancellationToken).ConfigureAwait(false);
            _cached = (snapshot, _time.GetUtcNow());
            return snapshot;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<MonitorSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        if (_previous is not { } previous || _time.GetUtcNow() - previous.At > MaxRateWindow)
        {
            previous = (_sampler.Sample(), _time.GetUtcNow());
            await _delay(FirstSampleDelay, cancellationToken).ConfigureAwait(false);
        }

        var sensors = await _sensors.ReadAsync(cancellationToken).ConfigureAwait(false);
        var gpu = _gpu.Read();
        var current = _sampler.Sample();
        var now = _time.GetUtcNow();
        _previous = (current, now);
        var seconds = Math.Max(0.001, (now - previous.At).TotalSeconds);

        var temperatures = (sensors?.Temperatures ?? [])
            .Concat(gpu?.Temperatures ?? [])
            .Where(reading => TemperatureLimits.IsPlausible(reading.Celsius))
            .OrderBy(reading => reading.Kind)
            .Select(reading => new TemperatureStatus(
                reading.Name,
                reading.Kind,
                Math.Round(reading.Celsius, 1),
                TemperatureLimits.Classify(reading.Kind, reading.Celsius)))
            .ToList();
        var whea = ReadWhea(now);

        return new MonitorSnapshot(
            CpuPercent(previous.Sample, current),
            gpu?.Name,
            gpu?.LoadPercent is { } load ? Percent(load) : null,
            current.MemoryUsedBytes,
            current.MemoryTotalBytes,
            current.Volumes.Select(volume => ToStatus(volume, previous.Sample, seconds)).ToList(),
            Rate(previous.Sample.NetworkReceivedBytes, current.NetworkReceivedBytes, seconds),
            Rate(previous.Sample.NetworkSentBytes, current.NetworkSentBytes, seconds),
            temperatures,
            sensors switch
            {
                null => SensorServiceStatus.NotRunning,
                { DriverInstalled: false } => SensorServiceStatus.DriverMissing,
                _ => SensorServiceStatus.Connected,
            },
            whea,
            temperatures.Select(reading => reading.Level).Append(whea.Level).Max());
    }

    private WheaStatus ReadWhea(DateTimeOffset now)
    {
        if (_wheaCache is not { } cache || now - cache.At > WheaLifetime)
        {
            IReadOnlyList<WheaEvent>? events;
            try
            {
                events = _whea.Read(now - WheaHistory, MaxWheaEvents);
            }
            catch (Exception)
            {
                // Reported to the client as "could not be read", never as "no errors".
                events = null;
            }

            cache = (events, now);
            _wheaCache = cache;
        }

        var recent = (cache.Events ?? []).Where(item => now - item.TimeUtc <= WheaAlertWindow).ToList();
        var errors = recent.Count(item => item.Severity == WheaSeverity.Error);
        var corrected = recent.Count(item => item.Severity == WheaSeverity.Corrected);
        var level = errors > 0 ? AlertLevel.Critical
            : corrected > 0 ? AlertLevel.Warning
            : AlertLevel.Normal;
        return new WheaStatus(level, errors, corrected, cache.Events);
    }

    private static double CpuPercent(SystemSample before, SystemSample after)
    {
        var total = after.CpuTotalTicks - before.CpuTotalTicks;
        var idle = after.CpuIdleTicks - before.CpuIdleTicks;
        return total <= 0 ? 0 : Percent(100.0 * (total - idle) / total);
    }

    private static VolumeStatus ToStatus(VolumeSample volume, SystemSample before, double seconds)
    {
        var old = before.Volumes.FirstOrDefault(item => item.Name == volume.Name) ?? volume;
        var clock = volume.ClockTicks - old.ClockTicks;
        var active = clock <= 0 ? 0 : Percent(100.0 * (clock - (volume.IdleTicks - old.IdleTicks)) / clock);
        return new VolumeStatus(
            volume.Name,
            volume.UsedBytes,
            volume.TotalBytes,
            active,
            Rate(old.ReadBytes, volume.ReadBytes, seconds),
            Rate(old.WrittenBytes, volume.WrittenBytes, seconds));
    }

    /// <summary>Counters restart when an adapter or disk is replaced; that is not negative traffic.</summary>
    private static long Rate(long before, long after, double seconds) =>
        after <= before ? 0 : (long)((after - before) / seconds);

    private static double Percent(double value) => Math.Round(Math.Clamp(value, 0, 100), 1);
}
