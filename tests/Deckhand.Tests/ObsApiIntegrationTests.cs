using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Deckhand.Core.Obs;

namespace Deckhand.Tests;

[Collection(ApiTestCollection.Name)]
public sealed class ObsApiIntegrationTests
{
    private static readonly string[] CommandPaths =
    [
        "/api/obs/record/start",
        "/api/obs/record/stop",
        "/api/obs/record/pause",
        "/api/obs/record/resume",
        "/api/obs/stream/start",
        "/api/obs/stream/stop",
        "/api/obs/scenes/abc/activate",
        "/api/obs/inputs/abc/mute",
        "/api/obs/inputs/abc/unmute",
    ];

    [Fact]
    public async Task ObsEndpoints_RequireValidBearerToken()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var host = new ApiTestHost(obsPort: server.Port);
        using var client = host.CreateClient();

        using var state = await client.GetAsync("/api/obs");
        Assert.Equal(HttpStatusCode.Unauthorized, state.StatusCode);
        foreach (var path in CommandPaths)
        {
            using var response = await client.PostAsJsonAsync(path, new { confirm = true });
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        Assert.Equal(0, server.ConnectionCount);
    }

    [Fact]
    public async Task State_IsReturnedWithoutThePassword()
    {
        await using var server = await FakeObsServer.StartAsync();
        server.Password = "obs-password-value";
        await using var host = new ApiTestHost(obsPort: server.Port);
        host.ObsSettings.SetPassword("obs-password-value");
        using var client = host.CreateAuthorizedClient();

        var text = await client.GetStringAsync("/api/obs");

        Assert.DoesNotContain("obs-password-value", text);
        using var body = JsonDocument.Parse(text);
        var root = body.RootElement;
        Assert.Equal("connected", root.GetProperty("connection").GetString());
        Assert.False(root.GetProperty("stream").GetProperty("active").GetBoolean());
        Assert.False(root.GetProperty("record").GetProperty("paused").GetBoolean());
        Assert.False(root.TryGetProperty("replayBufferActive", out _));
        Assert.Equal(3, root.GetProperty("scenes").GetArrayLength());
        Assert.Equal(2, root.GetProperty("inputs").GetArrayLength());
    }

    [Theory]
    [InlineData("/api/obs/stream/start")]
    [InlineData("/api/obs/stream/stop")]
    [InlineData("/api/obs/record/stop")]
    public async Task DisruptiveCommands_NeedConfirmation(string path)
    {
        await using var server = await FakeObsServer.StartAsync();
        server.RecordActive = true;
        await using var host = new ApiTestHost(obsPort: server.Port);
        using var client = host.CreateAuthorizedClient();

        using var missing = await client.PostAsync(path, content: null);
        await AssertErrorAsync(missing, HttpStatusCode.BadRequest, "confirmation_required");
        using var declined = await client.PostAsJsonAsync(path, new { confirm = false });
        await AssertErrorAsync(declined, HttpStatusCode.BadRequest, "confirmation_required");

        Assert.Empty(server.Commands);
    }

    [Fact]
    public async Task Commands_ReturnTheNewState()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var host = new ApiTestHost(obsPort: server.Port);
        using var client = host.CreateAuthorizedClient();

        using var started = await client.PostAsync("/api/obs/record/start", content: null);
        Assert.True((await ReadAsync(started)).GetProperty("record").GetProperty("active").GetBoolean());
        using var stopped = await client.PostAsJsonAsync("/api/obs/record/stop", new { confirm = true });
        Assert.False((await ReadAsync(stopped)).GetProperty("record").GetProperty("active").GetBoolean());

        var sceneId = ObsService.CreateId("Ending");
        using var scene = await client.PostAsync($"/api/obs/scenes/{sceneId}/activate", content: null);
        Assert.Equal(sceneId, (await ReadAsync(scene)).GetProperty("currentSceneId").GetString());

        using var muted = await client.PostAsync(
            $"/api/obs/inputs/{ObsService.CreateId("Mic/Aux")}/mute",
            content: null);
        Assert.Equal(HttpStatusCode.OK, muted.StatusCode);
        Assert.True(server.AudioInputs["Mic/Aux"]);
    }

    [Fact]
    public async Task Failures_HaveStableCodes()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var host = new ApiTestHost(obsPort: server.Port);
        using var client = host.CreateAuthorizedClient();

        using var scene = await client.PostAsync("/api/obs/scenes/unknown/activate", content: null);
        await AssertErrorAsync(scene, HttpStatusCode.NotFound, "obs_scene_not_found");
        using var pause = await client.PostAsync("/api/obs/record/pause", content: null);
        await AssertErrorAsync(pause, HttpStatusCode.Conflict, "obs_not_recording");
        using var proxy = await client.PostAsJsonAsync("/api/obs/request", new { requestType = "StartStream" });
        Assert.Equal(HttpStatusCode.NotFound, proxy.StatusCode);
    }

    [Fact]
    public async Task ClosingObs_IsRefusedWhileBusy()
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateAuthorizedClient();
        host.AppRuntime.SetRunning("obs", true);
        host.ObsActivity = ObsActivity.Recording;

        using var busy = await client.PostAsync("/api/apps/obs/close", content: null);
        await AssertErrorAsync(busy, HttpStatusCode.Conflict, "obs_recording");
        host.ObsActivity = ObsActivity.Unverified;
        using var unverified = await client.PostAsync("/api/apps/obs/close", content: null);
        await AssertErrorAsync(unverified, HttpStatusCode.Conflict, "obs_state_unverified");
        Assert.Equal(0, host.AppRuntime.GracefulCloseCount);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(code, body.GetProperty("error").GetString());
    }
}
