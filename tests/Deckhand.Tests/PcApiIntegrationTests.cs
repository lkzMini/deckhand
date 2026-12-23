using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Deckhand.Core.Audio;
using Deckhand.Core.Obs;
using Deckhand.Core.Power;
using Deckhand.Core.Share;
using Deckhand.Core.StreamMode;

namespace Deckhand.Tests;

[Collection(ApiTestCollection.Name)]
public sealed class PcApiIntegrationTests
{
    [Fact]
    public async Task EveryRoute_RequiresABearerToken()
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateClient();
        foreach (var path in new[] { "/api/pc", "/api/winget" })
        {
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        string[] commands =
        [
            "power/lock", "power/sleep", "power/restart", "power/shutdown", "power/cancel", "audio/volume",
            "audio/mute", "audio/unmute", "audio/microphone/mute", "audio/microphone/unmute",
            "audio/media/play-pause", "audio/media/next", "audio/media/previous", "audio/media/stop",
            "share/link", "share/text", "winget/scan", "winget/upgrade", "winget/cancel", "obs/stream-mode/start",
        ];
        foreach (var command in commands)
        {
            using var response = await client.PostAsJsonAsync($"/api/{command}", new { confirm = true, percent = 1 });
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        Assert.Empty(host.PowerRuntime.Executed);
        Assert.Empty(host.Audio.Keys);
        Assert.Empty(host.WingetRunner.Calls);
    }

    [Theory]
    [InlineData("lock")]
    [InlineData("sleep")]
    [InlineData("restart")]
    [InlineData("shutdown")]
    public async Task Power_NeedsConfirmation(string action)
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateAuthorizedClient();

        using var missing = await client.PostAsync($"/api/power/{action}", null);
        using var denied = await client.PostAsJsonAsync($"/api/power/{action}", new { confirm = false });

        Assert.Equal("confirmation_required", await ErrorAsync(missing, HttpStatusCode.BadRequest));
        Assert.Equal("confirmation_required", await ErrorAsync(denied, HttpStatusCode.BadRequest));
        Assert.Empty(host.PowerRuntime.Executed);
        Assert.Null(host.Power.GetState().Pending);
    }

    [Fact]
    public async Task Restart_CanBeCancelled()
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateAuthorizedClient();

        using var scheduled = await PostAsync(client, "/api/power/restart", new { confirm = true });
        var pending = scheduled.RootElement.GetProperty("power").GetProperty("pending");
        Assert.Equal("restart", pending.GetProperty("action").GetString());
        Assert.Equal(30, pending.GetProperty("secondsRemaining").GetInt32());

        using var cancelled = await PostAsync(client, "/api/power/cancel", new { });
        Assert.False(cancelled.RootElement.GetProperty("power").TryGetProperty("pending", out _));
        host.PowerDelay.Elapse();
        await host.Power.Countdown;
        Assert.Empty(host.PowerRuntime.Executed);

        using var again = await client.PostAsync("/api/power/cancel", null);
        Assert.Equal("nothing_to_cancel", await ErrorAsync(again, HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Shutdown_IsRefusedWhileObsRecords()
    {
        await using var host = new ApiTestHost();
        host.ObsActivity = ObsActivity.Recording;
        using var client = host.CreateAuthorizedClient();

        using var response = await client.PostAsJsonAsync("/api/power/shutdown", new { confirm = true });

        Assert.Equal("obs_recording", await ErrorAsync(response, HttpStatusCode.Conflict));
    }

    [Fact]
    public async Task Audio_ChangesVolumeAndMutes()
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateAuthorizedClient();

        using (await PostAsync(client, "/api/audio/volume", new { percent = 35 }))
        using (await PostAsync(client, "/api/audio/mute", new { }))
        using (await PostAsync(client, "/api/audio/media/next", new { }))
        using (var body = await PostAsync(client, "/api/audio/microphone/mute", new { }))
        {
            var audio = body.RootElement.GetProperty("audio");
            Assert.Equal(35, audio.GetProperty("output").GetProperty("percent").GetInt32());
            Assert.True(audio.GetProperty("output").GetProperty("muted").GetBoolean());
            Assert.True(audio.GetProperty("microphone").GetProperty("muted").GetBoolean());
        }

        Assert.Equal([MediaKey.Next], host.Audio.Keys);
        foreach (object body in new object[] { new { percent = 101 }, new { percent = -1 }, new { } })
        {
            using var response = await client.PostAsJsonAsync("/api/audio/volume", body);
            Assert.Equal("invalid_volume", await ErrorAsync(response, HttpStatusCode.BadRequest));
        }
    }

    [Fact]
    public async Task MissingOrBrokenAudio_DoesNotHideThePowerControls()
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateAuthorizedClient();
        host.Audio.State = new AudioState(null, null);
        using var missing = await client.PostAsync("/api/audio/microphone/mute", null);
        Assert.Equal("audio_device_missing", await ErrorAsync(missing, HttpStatusCode.Conflict));

        host.Audio.Failure = new InvalidOperationException("driver detail");
        using var state = await client.GetAsync("/api/pc");
        Assert.Equal(HttpStatusCode.OK, state.StatusCode);
        using var broken = await client.PostAsync("/api/audio/media/stop", null);
        Assert.DoesNotContain("driver detail", await broken.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.InternalServerError, broken.StatusCode);
    }

    [Theory]
    [InlineData("https://example.com/watch?v=1&t=2#top", "https://example.com/watch?v=1&t=2#top")]
    [InlineData("  HTTP://EXAMPLE.com  ", "http://example.com/")]
    [InlineData("https://example.com/\"quoted\"", "https://example.com/%22quoted%22")]
    public async Task Links_OpenInTheBrowser(string link, string expected)
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateAuthorizedClient();

        using var body = await PostAsync(client, "/api/share/link", new { url = link });

        Assert.Equal("opened", body.RootElement.GetProperty("outcome").GetString());
        Assert.Equal(expected, Assert.Single(host.ShareRuntime.Links).AbsoluteUri);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("example.com")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData(@"C:\Windows\System32\calc.exe")]
    [InlineData(@"\\server\share\app.exe")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ms-settings:privacy")]
    [InlineData("ftp://example.com/file")]
    [InlineData("https://bank.example@evil.example/")]
    [InlineData("https://example.com/a b")]
    [InlineData("https://example.com/\nhttps://evil.example")]
    [InlineData("https://")]
    public async Task OtherLinks_AreRefused(string? link)
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateAuthorizedClient();

        using var response = await client.PostAsJsonAsync("/api/share/link", new { url = link });

        Assert.Equal("invalid_link", await ErrorAsync(response, HttpStatusCode.BadRequest));
        Assert.Empty(host.ShareRuntime.Links);
    }

    [Fact]
    public async Task Text_GoesToTheClipboardOnly()
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateAuthorizedClient();
        var longest = new string('€', ShareService.MaxTextLength);

        // The Android client sends plain UTF-8; the default .NET encoder would escape every character.
        using var content = new StringContent($"{{\"text\":\"{longest}\"}}", Encoding.UTF8, "application/json");
        using (var response = await client.PostAsync("/api/share/text", content))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(longest, host.ShareRuntime.Clipboard);
        }

        using var tooLong = await client.PostAsJsonAsync("/api/share/text", new { text = new string('a', 4001) });
        Assert.Equal("invalid_text", await ErrorAsync(tooLong, HttpStatusCode.BadRequest));
        Assert.Empty(host.ShareRuntime.Links);
    }

    [Fact]
    public async Task Winget_ScansThenUpgradesTheSelection()
    {
        await using var host = new ApiTestHost();
        host.WingetRunner.ListOutput = WingetTests.SampleOutput;
        using var client = host.CreateAuthorizedClient();

        using (await PostAsync(client, "/api/winget/scan", new { }))
        {
            await host.Winget.Work;
        }

        using var list = JsonDocument.Parse(await client.GetStringAsync("/api/winget"));
        Assert.Equal(3, list.RootElement.GetProperty("items").GetArrayLength());

        using var unconfirmed = await client.PostAsJsonAsync("/api/winget/upgrade", new { ids = new[] { "7zip.7zip" } });
        Assert.Equal("confirmation_required", await ErrorAsync(unconfirmed, HttpStatusCode.BadRequest));
        using var unknown = await client.PostAsJsonAsync(
            "/api/winget/upgrade",
            new { ids = new[] { "Other.App" }, confirm = true });
        Assert.Equal("winget_selection_invalid", await ErrorAsync(unknown, HttpStatusCode.Conflict));
        using var all = await client.PostAsJsonAsync(
            "/api/winget/upgrade",
            new { ids = new[] { "7zip.7zip", "REALiX.HWiNFO", "Ubisoft.Connect" }, confirm = true });
        Assert.Equal("confirm_all_required", await ErrorAsync(all, HttpStatusCode.BadRequest));
        Assert.Single(host.WingetRunner.Calls);

        using (await PostAsync(client, "/api/winget/upgrade", new { ids = new[] { "7zip.7zip" }, confirm = true }))
        {
            await host.Winget.Work;
        }

        using var done = JsonDocument.Parse(await client.GetStringAsync("/api/winget"));
        Assert.Equal("done", done.RootElement.GetProperty("items")[0].GetProperty("status").GetString());
    }

    [Fact]
    public async Task StreamMode_PreparesObsSceneAndAppsWithoutStreaming()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var host = new ApiTestHost(obsPort: server.Port);
        host.StreamModeStore.Save(new StreamModeSettings(["discord", "removed-app", "obs"], "Starting soon"));
        using var client = host.CreateAuthorizedClient();

        using (var started = await PostAsync(client, "/api/obs/stream-mode/start", new { }))
        {
            Assert.True(started.RootElement.GetProperty("streamMode").GetProperty("configured").GetBoolean());
        }

        await host.StreamMode.Work;

        var state = host.StreamMode.GetState();
        Assert.False(state.Running);
        Assert.Equal(["OBS Studio", "Scene \"Starting soon\"", "Discord"], state.Steps.Select(step => step.Name));
        Assert.All(state.Steps, step => Assert.Equal(StreamModeStepStatus.Done, step.Status));
        Assert.Equal("Starting soon", server.CurrentScene);
        Assert.False(server.StreamActive);
        Assert.False(server.RecordActive);
        Assert.Contains("start:discord", host.AppRuntime.Calls);
        Assert.DoesNotContain("start:claude", host.AppRuntime.Calls);
    }

    [Fact]
    public async Task StreamMode_ContinuesAfterAFailedStep()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var host = new ApiTestHost(obsPort: server.Port);
        host.StreamModeStore.Save(new StreamModeSettings(["discord"], "Deleted scene"));

        await host.StreamMode.StartAsync();
        await host.StreamMode.Work;

        var steps = host.StreamMode.GetState().Steps;
        Assert.Equal("obs_scene_not_found", steps[1].ErrorCode);
        Assert.Equal(StreamModeStepStatus.Done, steps[2].Status);

        host.Time.Advance(TimeSpan.FromMinutes(3));
        Assert.Empty(host.StreamMode.GetState().Steps);
    }

    [Fact]
    public async Task StreamMode_IsRefusedWhenLiveOrNotConfigured()
    {
        await using var server = await FakeObsServer.StartAsync();
        await using var host = new ApiTestHost(obsPort: server.Port);
        using var client = host.CreateAuthorizedClient();

        using var missing = await client.PostAsync("/api/obs/stream-mode/start", null);
        Assert.Equal("stream_mode_not_configured", await ErrorAsync(missing, HttpStatusCode.Conflict));

        host.StreamModeStore.Save(new StreamModeSettings(["discord"], "Ending"));
        server.StreamActive = true;
        host.Time.Advance(TimeSpan.FromSeconds(1));
        using var live = await client.PostAsync("/api/obs/stream-mode/start", null);
        Assert.Equal("obs_streaming", await ErrorAsync(live, HttpStatusCode.Conflict));
        Assert.Equal("Game", server.CurrentScene);
        Assert.Empty(host.AppRuntime.Calls);
    }

    private static async Task<JsonDocument> PostAsync(HttpClient client, string path, object body)
    {
        using var response = await client.PostAsJsonAsync(path, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    private static async Task<string?> ErrorAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.Equal(expected, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("error").GetString();
    }
}
