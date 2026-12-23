using System.Diagnostics;
using Deckhand.Core.Obs;

namespace Deckhand.Tests;

public sealed class ObsServiceTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly ManualTimeProvider _time = new();
    private readonly FakeObsProcessProbe _process = new();

    private string SettingsPath => Path.Combine(_temp.Path, "obs.json");

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Authentication_MatchesTheProtocolDocumentationExample()
    {
        // base64(sha256(base64(sha256(password + salt)) + challenge)), values from the protocol document.
        Assert.Equal(
            "1Ct943GAT+6YQUUX47Ia/ncufilbe6+oD6lY+5kaCu4=",
            ObsWebSocketSession.ComputeAuthentication(
                "supersecretpassword",
                "lM1GncleQOaCu9lT1yeUZhFYnqhsLLP1G5lAGo3ixaI=",
                "+IxH4CnCiqpX1rM9scsNynZzbOe4KhDeYcTNS3PDaeY="));
    }

    [Fact]
    public void Password_IsStoredProtectedAndCanBeRemoved()
    {
        var store = new ObsSettingsStore(SettingsPath, new FakeSecretProtector());
        Assert.False(store.HasPassword);

        store.SetPassword("hunter2-secret");

        Assert.Equal("hunter2-secret", store.GetPassword());
        Assert.DoesNotContain("hunter2-secret", File.ReadAllText(SettingsPath));

        // Another user's (or a damaged) file reads as "no password" instead of failing.
        File.WriteAllText(SettingsPath, """{ "protectedPassword": "AAAA" }""");
        Assert.Null(store.GetPassword());

        store.ClearPassword();
        Assert.False(File.Exists(SettingsPath));
    }

    [Fact]
    public async Task Snapshot_ReportsScenesInputsAndOutputs()
    {
        await using var server = await FakeObsServer.StartAsync();
        server.Password = "right";
        server.RecordActive = true;
        await using var obs = CreateService(server.Port, "right");

        var snapshot = await obs.GetSnapshotAsync();

        Assert.Equal(ObsConnectionStatus.Connected, snapshot.Status);
        var state = snapshot.State!;
        Assert.Equal(["Starting soon", "Game", "Ending"], state.Scenes.Select(scene => scene.Name));
        Assert.Equal(ObsService.CreateId("Game"), state.CurrentSceneId);
        Assert.Equal(["Mic/Aux", "Desktop Audio"], state.AudioInputs.Select(input => input.Name));
        Assert.Equal([false, true], state.AudioInputs.Select(input => input.Muted));
        Assert.True(state.Outputs.Record.Active);
        Assert.Equal(2500, state.Outputs.Record.DurationMs);
        Assert.False(state.Outputs.Stream.Active);
        Assert.Null(state.Outputs.ReplayBufferActive);
        Assert.False(state.Outputs.VirtualCameraActive);
        Assert.Empty(server.Commands);
    }

    [Fact]
    public async Task Snapshot_ListsAudioLikeTheObsMixer()
    {
        await using var server = await FakeObsServer.StartAsync();
        // OBS answers GetInputMute for all of these, whether or not they produce audio.
        foreach (var (name, kind) in new[]
        {
            ("Window", "window_capture"), ("Window with audio", "window_capture"),
            ("Game", "game_capture"), ("Browser", "browser_source"),
            ("Browser with audio", "browser_source"),
            ("Other scene", "wasapi_process_output_capture"), ("Hidden", "wasapi_output_capture"),
        })
        {
            server.AudioInputs[name] = false;
            server.InputKinds[name] = kind;
        }

        server.AudioInputs.Remove("Desktop Audio");
        server.InputSettings["Window with audio"] = new() { ["capture_audio"] = true };
        server.InputSettings["Browser with audio"] = new() { ["reroute_audio"] = true };
        server.InactiveSources.Add("Other scene");
        server.HiddenInMixer.Add("Hidden");
        await using var obs = CreateService(server.Port);

        var inputs = (await obs.GetSnapshotAsync()).State!.AudioInputs;

        Assert.Equal(
            ["Mic/Aux", "Window with audio", "Browser with audio"],
            inputs.Where(input => input.InMixer).Select(input => input.Name));
        // Inputs that have audio but are not in the mixer now can still be arranged on the PC.
        Assert.Equal(
            ["Other scene", "Hidden"],
            inputs.Where(input => !input.InMixer).Select(input => input.Name));
    }

    [Fact]
    public async Task Snapshot_ReusesConnectionAndShortCache()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var obs = CreateService(server.Port);

        var first = await obs.GetSnapshotAsync();
        Assert.Same(first, await obs.GetSnapshotAsync());
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.NotSame(first, await obs.GetSnapshotAsync());
        Assert.Equal(1, server.ConnectionCount);

        server.DropConnections();
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(ObsConnectionStatus.Connected, (await obs.GetSnapshotAsync()).Status);
        Assert.Equal(2, server.ConnectionCount);
    }

    [Fact]
    public async Task Snapshot_ReportsWhyObsIsNotAvailable()
    {
        await using var obs = CreateService(ApiTestHost.GetFreeTcpPort());

        Assert.Equal(ObsConnectionStatus.Unavailable, (await obs.GetSnapshotAsync()).Status);
        _process.Running = false;
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(ObsConnectionStatus.NotRunning, (await obs.GetSnapshotAsync()).Status);
        var error = await Assert.ThrowsAsync<ObsOperationException>(() => obs.StartRecordAsync());
        Assert.Equal("obs_not_running", error.ErrorCode);
    }

    [Fact]
    public async Task RejectedPassword_IsNotRetriedUntilChangedOrDelayPassed()
    {
        await using var server = await FakeObsServer.StartAsync();
        server.Password = "right";
        var settings = new ObsSettingsStore(SettingsPath, new FakeSecretProtector());
        await using var obs = new ObsService(settings, _process, _time, server.Port);

        Assert.Equal(ObsConnectionStatus.PasswordRequired, (await obs.GetSnapshotAsync()).Status);

        settings.SetPassword("wrong");
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(ObsConnectionStatus.AuthenticationFailed, (await obs.GetSnapshotAsync()).Status);
        var connections = server.ConnectionCount;
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(ObsConnectionStatus.AuthenticationFailed, (await obs.GetSnapshotAsync()).Status);
        Assert.Equal(connections, server.ConnectionCount);

        settings.SetPassword("right");
        _time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(ObsConnectionStatus.Connected, (await obs.GetSnapshotAsync()).Status);
    }

    [Fact]
    public async Task Commands_AreIdempotentAndUseTheirOwnRequest()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var obs = CreateService(server.Port);

        Assert.True((await obs.StartRecordAsync()).State!.Outputs.Record.Active);
        await obs.StartRecordAsync();
        Assert.True((await obs.PauseRecordAsync()).State!.Outputs.Record.Paused);
        await obs.PauseRecordAsync();
        Assert.False((await obs.ResumeRecordAsync()).State!.Outputs.Record.Paused);
        Assert.False((await obs.StopRecordAsync()).State!.Outputs.Record.Active);
        await obs.StopRecordAsync();
        Assert.True((await obs.StartStreamAsync()).State!.Outputs.Stream.Active);
        await obs.StopStreamAsync();

        Assert.Equal(
            ["StartRecord", "PauseRecord", "ResumeRecord", "StopRecord", "StartStream", "StopStream"],
            server.Commands);
        var error = await Assert.ThrowsAsync<ObsOperationException>(() => obs.PauseRecordAsync());
        Assert.Equal("obs_not_recording", error.ErrorCode);
    }

    [Fact]
    public async Task ScenesAndInputs_AreResolvedFromTheLiveListOnly()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var obs = CreateService(server.Port);

        var snapshot = await obs.ActivateSceneAsync(ObsService.CreateId("Ending"));
        Assert.Equal(ObsService.CreateId("Ending"), snapshot.State!.CurrentSceneId);
        snapshot = await obs.SetInputMutedAsync(ObsService.CreateId("Mic/Aux"), muted: true);
        Assert.True(snapshot.State!.AudioInputs[0].Muted);

        var scene = await Assert.ThrowsAsync<ObsOperationException>(() => obs.ActivateSceneAsync("Ending"));
        Assert.Equal("obs_scene_not_found", scene.ErrorCode);
        var input = await Assert.ThrowsAsync<ObsOperationException>(
            () => obs.SetInputMutedAsync(ObsService.CreateId("Webcam"), muted: true));
        Assert.Equal("obs_input_not_found", input.ErrorCode);
        Assert.Equal(["SetCurrentProgramScene", "SetInputMute"], server.Commands);
    }

    [Fact]
    public async Task RefusedCommand_IsReportedAndNotRepeated()
    {
        await using var server = await FakeObsServer.StartAsync();
        server.FailingRequests.Add("StartRecord");
        await using var obs = CreateService(server.Port);

        var error = await Assert.ThrowsAsync<ObsOperationException>(() => obs.StartRecordAsync());

        Assert.Equal("obs_request_failed", error.ErrorCode);
        Assert.Single(server.Commands);
        Assert.Equal(ObsActivity.Idle, await obs.GetActivityAsync());
    }

    [Fact]
    public async Task Activity_CoversEveryOutput()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var obs = CreateService(server.Port);
        Assert.Equal(ObsActivity.Idle, await obs.GetActivityAsync());

        server.VirtualCameraActive = true;
        Assert.Equal(ObsActivity.VirtualCameraActive, await obs.GetActivityAsync());
        server.ReplayBufferActive = true;
        Assert.Equal(ObsActivity.ReplayBufferActive, await obs.GetActivityAsync());
        server.RecordActive = true;
        server.RecordPaused = true;
        Assert.Equal(ObsActivity.Recording, await obs.GetActivityAsync());
        server.StreamActive = true;
        Assert.Equal(ObsActivity.Streaming, await obs.GetActivityAsync());

        _process.Running = false;
        Assert.Equal(ObsActivity.NotRunning, await obs.GetActivityAsync());
    }

    [Theory]
    [InlineData("GetStreamStatus")]
    [InlineData("GetRecordStatus")]
    [InlineData("GetReplayBufferStatus")]
    [InlineData("GetVirtualCamStatus")]
    public async Task Activity_IsUnverifiedWhenAnyOutputCannotBeRead(string request)
    {
        await using var server = await FakeObsServer.StartAsync();
        server.FailingRequests.Add(request);
        await using var obs = CreateService(server.Port);

        Assert.Equal(ObsActivity.Unverified, await obs.GetActivityAsync());
    }

    [Fact]
    public async Task Activity_IsUnverifiedWithoutAConnectionOrPassword()
    {
        await using var disconnected = CreateService(ApiTestHost.GetFreeTcpPort());
        Assert.Equal(ObsActivity.Unverified, await disconnected.GetActivityAsync());

        await using var server = await FakeObsServer.StartAsync();
        server.Password = "right";
        await using var unauthenticated = CreateService(server.Port);
        Assert.Equal(ObsActivity.Unverified, await unauthenticated.GetActivityAsync());
    }

    [Fact]
    public async Task Activity_TreatsAStreamThatIsStillConnectingAsStreaming()
    {
        await using var server = await FakeObsServer.StartAsync();
        server.StreamConnects = false;
        await using var obs = CreateService(server.Port);

        await obs.StartStreamAsync();
        Assert.Equal(ObsActivity.Streaming, await obs.GetActivityAsync());

        _time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(ObsActivity.Idle, await obs.GetActivityAsync());
    }

    [Fact]
    public async Task ClosedObsPort_FailsFast()
    {
        await using var obs = CreateService(ApiTestHost.GetFreeTcpPort());
        var watch = Stopwatch.StartNew();

        await obs.GetSnapshotAsync();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1.5), $"Took {watch.Elapsed}.");
    }

    private ObsService CreateService(int port, string? password = null)
    {
        var settings = new ObsSettingsStore(SettingsPath, new FakeSecretProtector());
        if (password is not null)
        {
            settings.SetPassword(password);
        }

        return new ObsService(settings, _process, _time, port);
    }
}
