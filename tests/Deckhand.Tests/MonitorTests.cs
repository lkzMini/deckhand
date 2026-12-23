using System.IO.Pipes;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text.Json;
using Deckhand.Core.Monitoring;

namespace Deckhand.Tests;

public sealed class MonitorServiceTests
{
    private readonly ManualTimeProvider _time = new();
    private readonly FakeSystemSampler _sampler = new();
    private readonly FakeGpuReader _gpu = new();
    private readonly FakeWheaEventReader _whea = new();
    private readonly FakeSensorServiceClient _sensors = new();

    [Fact]
    public async Task Rates_ComeFromTheDifferenceBetweenSamples()
    {
        _sampler.Samples.Enqueue(Sample(idle: 0, total: 0, received: 1000, read: 0, diskIdle: 0, diskClock: 0));
        _sampler.Samples.Enqueue(Sample(idle: 75, total: 100, received: 3000, read: 500, diskIdle: 90, diskClock: 100));

        var snapshot = await CreateService(TimeSpan.FromSeconds(2)).GetSnapshotAsync();

        Assert.Equal(25, snapshot.CpuPercent);
        Assert.Equal(1000, snapshot.NetworkReceivedBytesPerSecond);
        var volume = Assert.Single(snapshot.Volumes);
        Assert.Equal(250, volume.ReadBytesPerSecond);
        Assert.Equal(10, volume.ActivePercent);
        Assert.Equal(40, volume.UsedBytes);
    }

    [Fact]
    public async Task CountersThatRestart_DoNotProduceNegativeRates()
    {
        _sampler.Samples.Enqueue(Sample(idle: 50, total: 100, received: 5000, read: 900, diskIdle: 9, diskClock: 10));
        _sampler.Samples.Enqueue(Sample(idle: 0, total: 0, received: 10, read: 1, diskIdle: 0, diskClock: 0));

        var snapshot = await CreateService(TimeSpan.FromSeconds(1)).GetSnapshotAsync();

        Assert.Equal(0, snapshot.CpuPercent);
        Assert.Equal(0, snapshot.NetworkReceivedBytesPerSecond);
        Assert.Equal(0, snapshot.Volumes[0].ReadBytesPerSecond);
    }

    [Fact]
    public async Task Sampling_HappensOnlyOnRequestAndIsShared()
    {
        var service = CreateService(TimeSpan.Zero);
        Assert.Equal(0, _sampler.Calls);

        await service.GetSnapshotAsync();
        await service.GetSnapshotAsync();
        Assert.Equal(2, _sampler.Calls);

        _time.Advance(TimeSpan.FromSeconds(2));
        await service.GetSnapshotAsync();
        Assert.Equal(3, _sampler.Calls);

        // After a long pause the old sample would only give an average of the pause.
        _time.Advance(TimeSpan.FromMinutes(5));
        await service.GetSnapshotAsync();
        Assert.Equal(5, _sampler.Calls);
    }

    [Theory]
    [InlineData(TemperatureKind.Cpu, 84, AlertLevel.Normal)]
    [InlineData(TemperatureKind.Cpu, 85, AlertLevel.Warning)]
    [InlineData(TemperatureKind.Cpu, 95, AlertLevel.Critical)]
    [InlineData(TemperatureKind.GpuMemory, 95, AlertLevel.Normal)]
    [InlineData(TemperatureKind.Storage, 80, AlertLevel.Critical)]
    [InlineData(TemperatureKind.Motherboard, 120, AlertLevel.Normal)]
    public void TemperatureLimits_DependOnTheSensor(TemperatureKind kind, double celsius, AlertLevel expected) =>
        Assert.Equal(expected, TemperatureLimits.Classify(kind, celsius));

    [Fact]
    public async Task Temperatures_AreMergedAndUnreadableOnesDropped()
    {
        _gpu.Reading = new GpuReading(
            "GPU",
            50,
            [new("GPU Core", TemperatureKind.Gpu, 60), new("GPU Hot Spot", TemperatureKind.GpuHotSpot, 106)]);
        _sensors.Snapshot = new SensorServiceSnapshot(
            true,
            [new("CPU", TemperatureKind.Cpu, 70), new("Board", TemperatureKind.Motherboard, 0)]);

        var snapshot = await CreateService(TimeSpan.Zero).GetSnapshotAsync();

        Assert.Equal(["CPU", "GPU Core", "GPU Hot Spot"], snapshot.Temperatures.Select(item => item.Name));
        Assert.Equal(AlertLevel.Critical, snapshot.AlertLevel);
        Assert.Equal(SensorServiceStatus.Connected, snapshot.SensorService);
    }

    [Fact]
    public async Task EverythingElseWorksWithoutTheSensorService()
    {
        var snapshot = await CreateService(TimeSpan.Zero).GetSnapshotAsync();

        Assert.Equal(SensorServiceStatus.NotRunning, snapshot.SensorService);
        Assert.Null(snapshot.GpuName);
        Assert.Empty(snapshot.Temperatures);
        Assert.Equal(16, snapshot.MemoryTotalBytes);
        Assert.Equal(AlertLevel.Normal, snapshot.AlertLevel);
    }

    [Fact]
    public async Task Whea_AlertsOnRecentEventsOnly()
    {
        _whea.Events.Add(new(_time.GetUtcNow().AddDays(-1), 19, WheaSeverity.Corrected, "Corrected error"));
        _whea.Events.Add(new(_time.GetUtcNow().AddDays(-20), 18, WheaSeverity.Error, "Fatal error"));
        var service = CreateService(TimeSpan.Zero);

        var snapshot = await service.GetSnapshotAsync();
        Assert.Equal(AlertLevel.Warning, snapshot.Whea.Level);
        Assert.Equal(1, snapshot.Whea.RecentCorrected);
        Assert.Equal(0, snapshot.Whea.RecentErrors);
        Assert.Equal(2, snapshot.Whea.Events!.Count);

        _whea.Events.Insert(0, new(_time.GetUtcNow(), 18, WheaSeverity.Error, "Fatal error"));
        _time.Advance(TimeSpan.FromMinutes(1));
        snapshot = await service.GetSnapshotAsync();
        Assert.Equal(AlertLevel.Critical, snapshot.Whea.Level);
        Assert.Equal(AlertLevel.Critical, snapshot.AlertLevel);
    }

    [Fact]
    public async Task Whea_ReadFailureIsNotReportedAsHealthy()
    {
        _whea.Failure = new UnauthorizedAccessException();

        var snapshot = await CreateService(TimeSpan.Zero).GetSnapshotAsync();

        Assert.Null(snapshot.Whea.Events);
    }

    private MonitorService CreateService(TimeSpan firstSampleTakes) =>
        new(_sampler, _gpu, _whea, _sensors, _time, (_, _) =>
        {
            _time.Advance(firstSampleTakes);
            return Task.CompletedTask;
        });

    private static SystemSample Sample(
        long idle,
        long total,
        long received,
        long read,
        long diskIdle,
        long diskClock) =>
        new(idle, total, 8, 16, received, 0, [new VolumeSample("C:", 40, 100, read, 0, diskIdle, diskClock)]);
}

[SupportedOSPlatform("windows")]
public sealed class SensorPipeTests
{
    private static readonly SecurityIdentifier CurrentUser = WindowsIdentity.GetCurrent().User!;
    private static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);

    private readonly string _name = $"Deckhand.Tests.{Guid.NewGuid():N}";

    [Fact]
    public async Task Client_ReceivesSnapshotsRepeatedly()
    {
        var reads = 0;
        await using var server = StartServer(CurrentUser, () => new SensorServiceSnapshot(
            true,
            [new TemperatureReading("CPU", TemperatureKind.Cpu, 60 + ++reads)]));
        var client = new SensorPipeClient(CurrentUser, _name);

        Assert.Equal(61, (await client.ReadAsync(default))!.Temperatures[0].Celsius);
        var second = await client.ReadAsync(default);
        Assert.True(second!.DriverInstalled);
        Assert.Equal(new TemperatureReading("CPU", TemperatureKind.Cpu, 62), second.Temperatures[0]);
    }

    [Fact]
    public async Task Client_RejectsAPipeThatIsNotOwnedBySystem()
    {
        await using var server = StartServer(CurrentUser, () => new SensorServiceSnapshot(true, []));

        Assert.Null(await new SensorPipeClient(pipeName: _name).ReadAsync(default));
        Assert.Null(await new SensorPipeClient(System, _name).ReadAsync(default));
    }

    [Fact]
    public async Task Client_ReturnsNothingWhenTheServiceIsAbsent() =>
        Assert.Null(await new SensorPipeClient(CurrentUser, _name).ReadAsync(default));

    [Fact]
    public async Task Server_RefusesToShareAnExistingPipeName()
    {
        await using var impostor = new NamedPipeServerStream(_name, PipeDirection.Out, 4);

        var server = new SensorPipeServer(CurrentUser, CurrentUser, () => new SensorServiceSnapshot(true, []), _name);

        await Assert.ThrowsAnyAsync<Exception>(() => server.RunAsync(default));
    }

    [Fact]
    public async Task Pipe_AcceptsNoInputAndSurvivesRudeClients()
    {
        await using var server = StartServer(CurrentUser, () => new SensorServiceSnapshot(true, []));
        Assert.Throws<UnauthorizedAccessException>(() =>
        {
            using var writer = new NamedPipeClientStream(".", _name, PipeDirection.InOut);
            writer.Connect(1000);
        });

        for (var i = 0; i < 5; i++)
        {
            await using var rude = new NamedPipeClientStream(".", _name, PipeDirection.In);
            await rude.ConnectAsync(1000);
        }

        Assert.NotNull(await new SensorPipeClient(CurrentUser, _name).ReadAsync(default));
    }

    private RunningServer StartServer(SecurityIdentifier owner, Func<SensorServiceSnapshot> read) =>
        new(new SensorPipeServer(owner, CurrentUser, read, _name));

    private sealed class RunningServer : IAsyncDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _task;

        public RunningServer(SensorPipeServer server)
        {
            _task = server.RunAsync(_stop.Token);
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            await _task;
            _stop.Dispose();
        }
    }
}

[Collection(ApiTestCollection.Name)]
public sealed class MonitorApiIntegrationTests
{
    [Fact]
    public async Task Monitor_RequiresTokenAndReportsState()
    {
        await using var host = new ApiTestHost();
        using var anonymous = host.CreateClient();
        using var denied = await anonymous.GetAsync("/api/monitor");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Equal(0, host.Sampler.Calls);

        host.Gpu.Reading = new GpuReading("Test GPU", 42, [new("GPU Hot Spot", TemperatureKind.GpuHotSpot, 100)]);
        host.Whea.Events.Add(new(host.Time.GetUtcNow(), 19, WheaSeverity.Corrected, "Corrected hardware error"));
        using var client = host.CreateAuthorizedClient();
        var body = await client.GetFromJsonAsync<JsonElement>("/api/monitor");

        Assert.Equal("warning", body.GetProperty("alertLevel").GetString());
        Assert.Equal("Test GPU", body.GetProperty("gpu").GetProperty("name").GetString());
        Assert.Equal("notRunning", body.GetProperty("sensorService").GetString());
        var temperature = body.GetProperty("temperatures")[0];
        Assert.Equal("gpu", temperature.GetProperty("kind").GetString());
        Assert.Equal("warning", temperature.GetProperty("level").GetString());
        var whea = body.GetProperty("whea");
        Assert.True(whea.GetProperty("available").GetBoolean());
        Assert.Equal("corrected", whea.GetProperty("events")[0].GetProperty("severity").GetString());
    }
}
