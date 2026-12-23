using System.ComponentModel;
using System.Diagnostics.Eventing.Reader;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Deckhand.Core.Monitoring;
using LibreHardwareMonitor.Hardware;
using Microsoft.Win32.SafeHandles;

namespace Deckhand.Agent;

/// <summary>CPU, memory, disk and network counters that need no special rights.</summary>
internal sealed class WindowsSystemSampler : ISystemSampler
{
    private const uint IoctlDiskPerformance = 0x00070020;
    private const uint ShareReadWrite = 3;
    private const uint OpenExisting = 3;

    public SystemSample Sample()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
        {
            throw new Win32Exception();
        }

        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref memory))
        {
            throw new Win32Exception();
        }

        var (received, sent) = ReadNetwork();

        // Kernel time already includes idle time.
        return new SystemSample(
            idle,
            kernel + user,
            (long)(memory.TotalPhysical - memory.AvailablePhysical),
            (long)memory.TotalPhysical,
            received,
            sent,
            ReadVolumes());
    }

    /// <summary>
    /// Counts only adapters that lead somewhere. Virtual switches and filters repeat the same traffic.
    /// </summary>
    private static (long Received, long Sent) ReadNetwork()
    {
        long received = 0, sent = 0;
        foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (adapter.OperationalStatus != OperationalStatus.Up
                || adapter.NetworkInterfaceType is not (NetworkInterfaceType.Ethernet
                    or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.Wireless80211))
            {
                continue;
            }

            try
            {
                if (adapter.GetIPProperties().GatewayAddresses.Count > 0)
                {
                    var statistics = adapter.GetIPStatistics();
                    received += statistics.BytesReceived;
                    sent += statistics.BytesSent;
                }
            }
            catch (NetworkInformationException)
            {
                // The adapter disappeared while reading it.
            }
        }

        return (received, sent);
    }

    private static List<VolumeSample> ReadVolumes()
    {
        var result = new List<VolumeSample>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady)
                {
                    continue;
                }

                var name = drive.Name.TrimEnd('\\');
                var performance = ReadPerformance(name);
                result.Add(new VolumeSample(
                    name,
                    drive.TotalSize - drive.TotalFreeSpace,
                    drive.TotalSize,
                    performance.BytesRead,
                    performance.BytesWritten,
                    performance.IdleTime,
                    performance.QueryTime));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The volume was removed or locked while reading it.
            }
        }

        return result;
    }

    private static DiskPerformance ReadPerformance(string volume)
    {
        // Access 0 only queries the device; it cannot read or write data.
        using var handle = CreateFile($@"\\.\{volume}", 0, ShareReadWrite, 0, OpenExisting, 0, 0);
        return !handle.IsInvalid
            && DeviceIoControl(
                handle,
                IoctlDiskPerformance,
                0,
                0,
                out var performance,
                Marshal.SizeOf<DiskPerformance>(),
                out _,
                0)
            ? performance
            : default;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint Load;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DiskPerformance
    {
        public long BytesRead;
        public long BytesWritten;
        public long ReadTime;
        public long WriteTime;
        public long IdleTime;
        public uint ReadCount;
        public uint WriteCount;
        public uint QueueDepth;
        public uint SplitCount;
        public long QueryTime;
        public uint StorageDeviceNumber;
        public long StorageManagerName1;
        public long StorageManagerName2;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string name,
        uint access,
        uint share,
        nint security,
        uint disposition,
        uint flags,
        nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle device,
        uint code,
        nint input,
        int inputLength,
        out DiskPerformance output,
        int outputLength,
        out int returned,
        nint overlapped);
}

/// <summary>
/// GPU load and temperatures through the vendor driver, which needs no elevation. Closed after a minute
/// without requests.
/// </summary>
internal sealed class LibreGpuReader : IGpuReader, IDisposable
{
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromMinutes(1);

    private readonly object _gate = new();
    private readonly System.Threading.Timer _idleTimer;
    private Computer? _computer;

    public LibreGpuReader()
    {
        _idleTimer = new System.Threading.Timer(_ => Close());
    }

    public GpuReading? Read()
    {
        lock (_gate)
        {
            _idleTimer.Change(IdleTimeout, Timeout.InfiniteTimeSpan);
            try
            {
                if (_computer is null)
                {
                    var computer = new Computer { IsGpuEnabled = true };
                    computer.Open();
                    _computer = computer;
                }

                // With integrated graphics present, prefer the dedicated GPU, which has a hot spot or more sensors.
                var gpu = _computer.Hardware.MaxBy(hardware => hardware.Sensors.Length);
                if (gpu is null)
                {
                    return null;
                }

                gpu.Update();
                var load = gpu.Sensors.FirstOrDefault(sensor =>
                    sensor.SensorType == SensorType.Load && sensor.Name == "GPU Core")?.Value;
                var temperatures = gpu.Sensors
                    .Where(sensor => sensor.SensorType == SensorType.Temperature
                        && TemperatureLimits.IsPlausible(sensor.Value))
                    .Select(sensor => new TemperatureReading(sensor.Name, KindOf(sensor.Name), sensor.Value!.Value))
                    .ToList();
                return new GpuReading(gpu.Name, load, temperatures);
            }
            catch (Exception)
            {
                // Vendor driver failures (for example while it updates) must not break the rest.
                Close();
                return null;
            }
        }
    }

    public void Dispose()
    {
        _idleTimer.Dispose();
        Close();
    }

    private static TemperatureKind KindOf(string name) =>
        name.Contains("Hot", StringComparison.OrdinalIgnoreCase) ? TemperatureKind.GpuHotSpot
        : name.Contains("Memory", StringComparison.OrdinalIgnoreCase) ? TemperatureKind.GpuMemory
        : TemperatureKind.Gpu;

    private void Close()
    {
        lock (_gate)
        {
            _computer?.Close();
            _computer = null;
        }
    }
}

/// <summary>Reads hardware error events from the System log, which normal users may read.</summary>
internal sealed partial class WindowsWheaEventReader : IWheaEventReader
{
    private const int MaxDescriptionLength = 300;

    public IReadOnlyList<WheaEvent> Read(DateTimeOffset since, int maximum)
    {
        var age = (long)Math.Max(0, (DateTimeOffset.UtcNow - since).TotalMilliseconds);
        var query = new EventLogQuery(
            "System",
            PathType.LogName,
            "*[System[Provider[@Name='Microsoft-Windows-WHEA-Logger'] and "
            + $"TimeCreated[timediff(@SystemTime) <= {age}]]]")
        {
            ReverseDirection = true,
        };
        using var reader = new EventLogReader(query);
        var result = new List<WheaEvent>();
        while (result.Count < maximum && reader.ReadEvent() is { } record)
        {
            using (record)
            {
                result.Add(new WheaEvent(
                    new DateTimeOffset((record.TimeCreated ?? DateTime.UtcNow).ToUniversalTime()),
                    record.Id,
                    record.Level switch
                    {
                        1 or 2 => WheaSeverity.Error,
                        3 => WheaSeverity.Corrected,
                        _ => WheaSeverity.Information,
                    },
                    Describe(record)));
            }
        }

        return result;
    }

    private static string Describe(EventRecord record)
    {
        string? text = null;
        try
        {
            text = record.FormatDescription();
        }
        catch (EventLogException)
        {
            // The message table is unavailable; the event id is still useful.
        }

        text = Whitespace().Replace(text ?? string.Empty, " ").Trim();
        return text.Length switch
        {
            0 => $"Hardware event {record.Id}",
            > MaxDescriptionLength => string.Concat(text.AsSpan(0, MaxDescriptionLength), "..."),
            _ => text,
        };
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
