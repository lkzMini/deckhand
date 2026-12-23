using Deckhand.Core.Monitoring;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.PawnIo;

namespace Deckhand.SensorService;

/// <summary>
/// Reads CPU, motherboard and drive temperatures. Sensors are opened on the first request and closed
/// after a minute without requests, so nothing is polled while no phone shows the monitor.
/// </summary>
internal sealed class ElevatedSensorReader : IDisposable
{
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(1);

    /// <summary>Overall CPU sensors by vendor, best first; per-core values are only a fallback.</summary>
    private static readonly string[] PreferredCpuSensors =
        ["Core (Tctl/Tdie)", "Core (Tdie)", "CPU Package", "Core (Tctl)", "Core Average", "Core Max"];

    private readonly object _gate = new();
    private readonly Timer _idleTimer;
    private Computer? _computer;

    public ElevatedSensorReader()
    {
        _idleTimer = new Timer(_ => Close());
    }

    public SensorServiceSnapshot Read()
    {
        lock (_gate)
        {
            _idleTimer.Change(IdleTimeout, Timeout.InfiniteTimeSpan);
            var temperatures = new List<TemperatureReading>();
            foreach (var hardware in GetComputer().Hardware)
            {
                try
                {
                    hardware.Update();
                    foreach (var child in hardware.SubHardware)
                    {
                        child.Update();
                    }
                }
                catch (Exception)
                {
                    // One failing device must not hide the others.
                    continue;
                }

                temperatures.AddRange(ReadTemperatures(hardware));
            }

            return new SensorServiceSnapshot(PawnIo.IsInstalled, temperatures);
        }
    }

    public void Dispose()
    {
        _idleTimer.Dispose();
        Close();
    }

    private static IEnumerable<TemperatureReading> ReadTemperatures(IHardware hardware)
    {
        var sensors = hardware.Sensors
            .Concat(hardware.SubHardware.SelectMany(child => child.Sensors))
            .Where(sensor => sensor.SensorType == SensorType.Temperature
                && TemperatureLimits.IsPlausible(sensor.Value))
            .ToList();
        if (sensors.Count == 0)
        {
            return [];
        }

        switch (hardware.HardwareType)
        {
            case HardwareType.Cpu:
                var cpu = PreferredCpuSensors
                    .Select(name => sensors.FirstOrDefault(sensor => sensor.Name == name))
                    .FirstOrDefault(sensor => sensor is not null)
                    ?? sensors.MaxBy(sensor => sensor.Value)!;
                return [new TemperatureReading("CPU", TemperatureKind.Cpu, cpu.Value!.Value)];

            case HardwareType.Storage:
                // The first sensor is the drive's own overall temperature; others are limits or extras.
                return [new TemperatureReading(hardware.Name, TemperatureKind.Storage, sensors[0].Value!.Value)];

            case HardwareType.Motherboard:
                return sensors.Select(sensor =>
                    new TemperatureReading(sensor.Name, TemperatureKind.Motherboard, sensor.Value!.Value));

            default:
                return [];
        }
    }

    private Computer GetComputer()
    {
        if (_computer is null)
        {
            var computer = new Computer
            {
                IsCpuEnabled = true,
                IsMotherboardEnabled = true,
                IsStorageEnabled = true,
            };
            computer.Open();
            _computer = computer;
        }

        return _computer;
    }

    private void Close()
    {
        lock (_gate)
        {
            _computer?.Close();
            _computer = null;
        }
    }
}
