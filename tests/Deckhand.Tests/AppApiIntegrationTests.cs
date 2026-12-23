using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Deckhand.Core.Apps;

namespace Deckhand.Tests;

[Collection(ApiTestCollection.Name)]
public sealed class AppApiIntegrationTests
{
    [Fact]
    public async Task AppEndpoints_RequireValidBearerToken()
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateClient();

        var requests = new (HttpMethod Method, string Path)[]
        {
            (HttpMethod.Get, "/api/apps"),
            (HttpMethod.Post, "/api/apps/claude/launch"),
            (HttpMethod.Post, "/api/apps/claude/close"),
            (HttpMethod.Post, "/api/apps/claude/force-close"),
        };

        foreach (var (method, path) in requests)
        {
            using var request = new HttpRequestMessage(method, path);
            using var response = await client.SendAsync(request);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("unauthorized", body.RootElement.GetProperty("error").GetString());
        }

        Assert.Equal(0, host.AppRuntime.StartCount);
        Assert.Equal(0, host.AppRuntime.BringToFrontCount);
        Assert.Equal(0, host.AppRuntime.GracefulCloseCount);
        Assert.Equal(0, host.AppRuntime.ForceTerminateCount);
    }

    [Fact]
    public async Task GetApps_ReturnsAllowlistWithRunningStateAndPolicies()
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateClient();
        await AuthorizeAsync(host, client);
        host.AppRuntime.SetRunning("whatsapp", true);
        host.AppRuntime.SetRunning("obs", true);

        using var response = await client.GetAsync("/api/apps");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var apps = document.RootElement.GetProperty("apps").EnumerateArray().ToList();
        Assert.Equal(4, apps.Count);

        var claude = apps.Single(app => app.GetProperty("id").GetString() == "claude");
        Assert.Equal("Claude", claude.GetProperty("name").GetString());
        Assert.False(claude.GetProperty("running").GetBoolean());
        Assert.Equal("minimizeToTray", claude.GetProperty("closeBehavior").GetString());
        Assert.True(claude.GetProperty("forceCloseAllowed").GetBoolean());

        var whatsapp = apps.Single(app => app.GetProperty("id").GetString() == "whatsapp");
        Assert.True(whatsapp.GetProperty("running").GetBoolean());

        var discord = apps.Single(app => app.GetProperty("id").GetString() == "discord");
        Assert.Equal("minimizeToTray", discord.GetProperty("closeBehavior").GetString());
        Assert.True(discord.GetProperty("forceCloseAllowed").GetBoolean());

        var obs = apps.Single(app => app.GetProperty("id").GetString() == "obs");
        Assert.Equal("OBS Studio", obs.GetProperty("name").GetString());
        Assert.True(obs.GetProperty("running").GetBoolean());
        Assert.Equal("gracefulOnly", obs.GetProperty("closeBehavior").GetString());
        Assert.False(obs.GetProperty("forceCloseAllowed").GetBoolean());

        // Listing never performs launch/close actions.
        Assert.Equal(0, host.AppRuntime.StartCount);
        Assert.Equal(0, host.AppRuntime.GracefulCloseCount);
        Assert.Equal(0, host.AppRuntime.ForceTerminateCount);
    }

    [Fact]
    public async Task Launch_ReportsStartedThenBroughtToFrontThenAlreadyRunning()
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateClient();
        await AuthorizeAsync(host, client);

        using var started = await client.PostAsync("/api/apps/claude/launch", content: null);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode);
        await AssertJsonAsync(
            started,
            ("id", "claude"),
            ("running", true),
            ("outcome", "started"));

        // Running and successfully foregrounded.
        using var front = await client.PostAsync("/api/apps/claude/launch", content: null);
        Assert.Equal(HttpStatusCode.OK, front.StatusCode);
        await AssertJsonAsync(
            front,
            ("id", "claude"),
            ("running", true),
            ("outcome", "broughtToFront"));

        // Running but Windows refused to bring it to the foreground.
        host.AppRuntime.BringToFrontSetsForeground = false;
        host.AppRuntime.ActivationSetsForeground = false;
        using var already = await client.PostAsync("/api/apps/claude/launch", content: null);
        Assert.Equal(HttpStatusCode.OK, already.StatusCode);
        await AssertJsonAsync(
            already,
            ("id", "claude"),
            ("running", true),
            ("outcome", "alreadyRunning"));
        Assert.Equal(1, host.AppRuntime.StartCount);
    }

    [Fact]
    public async Task Launch_TrayHiddenSquirrelApp_UsesActivationAndVerifiesForeground()
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateClient();
        await AuthorizeAsync(host, client);
        host.AppRuntime.SetRunning("discord", true);
        host.AppRuntime.BringToFrontSetsForeground = false;
        host.AppRuntime.ActivationSetsForeground = true;

        using var response = await client.PostAsync("/api/apps/discord/launch", content: null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await AssertJsonAsync(
            response,
            ("id", "discord"),
            ("running", true),
            ("outcome", "broughtToFront"));
        Assert.Equal(1, host.AppRuntime.ActivationCount);
        Assert.Equal(0, host.AppRuntime.StartCount);
    }

    [Fact]
    public async Task Launch_IgnoresClientBodyAndOnlyUsesAllowlistId()
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateClient();
        await AuthorizeAsync(host, client);

        using var content = JsonContent.Create(new
        {
            path = @"C:\Windows\System32\cmd.exe",
            arguments = "/c calc",
            executable = @"C:\evil.exe",
            workingDirectory = @"C:\evil",
        });
        using var response = await client.PostAsync("/api/apps/claude/launch?path=C:\\evil.exe", content);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await AssertJsonAsync(
            response,
            ("id", "claude"),
            ("running", true),
            ("outcome", "started"));
        Assert.Equal(1, host.AppRuntime.StartCount);
        Assert.Equal("start:claude", Assert.Single(host.AppRuntime.Calls));
    }

    [Fact]
    public async Task Launch_Failure_ReturnsSanitizedError()
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateClient();
        await AuthorizeAsync(host, client);
        host.AppRuntime.StartException =
            new InvalidOperationException("secret path C:\\private\\claude.exe failed");

        using var response = await client.PostAsync("/api/apps/claude/launch", content: null);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("secret", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("private", body, StringComparison.OrdinalIgnoreCase);
        using var document = JsonDocument.Parse(body);
        Assert.Equal("launch_failed", document.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Close_UsesGracefulRequestAndNeverForceTerminates()
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateClient();
        await AuthorizeAsync(host, client);

        // Already stopped.
        using var stopped = await client.PostAsync("/api/apps/claude/close", content: null);
        Assert.Equal(HttpStatusCode.OK, stopped.StatusCode);
        await AssertJsonAsync(
            stopped,
            ("id", "claude"),
            ("running", false),
            ("outcome", "alreadyStopped"));

        // Visible app that exits gracefully.
        host.AppRuntime.SetRunning("claude", true);
        using var closed = await client.PostAsync("/api/apps/claude/close", content: null);
        Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        await AssertJsonAsync(
            closed,
            ("id", "claude"),
            ("running", false),
            ("outcome", "closed"));

        // Visible minimize-to-tray app that keeps running after WM_CLOSE.
        host.AppRuntime.SetRunning("discord", true);
        host.AppRuntime.ExitsOnGracefulClose = false;
        using var tray = await client.PostAsync("/api/apps/discord/close", content: null);
        Assert.Equal(HttpStatusCode.OK, tray.StatusCode);
        await AssertJsonAsync(
            tray,
            ("id", "discord"),
            ("running", true),
            ("outcome", "runningInTray"));

        // Hidden tray app needs no close message.
        host.AppRuntime.SetRunning("whatsapp", true);
        host.AppRuntime.SetVisibleWindow("whatsapp", false);
        var closeCallsBefore = host.AppRuntime.GracefulCloseCount;
        using var hidden = await client.PostAsync("/api/apps/whatsapp/close", content: null);
        Assert.Equal(HttpStatusCode.OK, hidden.StatusCode);
        await AssertJsonAsync(
            hidden,
            ("id", "whatsapp"),
            ("running", true),
            ("outcome", "runningInTray"));
        Assert.Equal(closeCallsBefore, host.AppRuntime.GracefulCloseCount);

        // OBS is graceful-only and reports stillRunning instead of closing in tray.
        host.AppRuntime.SetRunning("obs", true);
        using var obs = await client.PostAsync("/api/apps/obs/close", content: null);
        Assert.Equal(HttpStatusCode.OK, obs.StatusCode);
        await AssertJsonAsync(
            obs,
            ("id", "obs"),
            ("running", true),
            ("outcome", "stillRunning"));

        Assert.Equal(3, host.AppRuntime.GracefulCloseCount);
        Assert.Equal(0, host.AppRuntime.ForceTerminateCount);
    }

    [Fact]
    public async Task ForceClose_AllowedAppTerminates_AndOBSIsForbidden()
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateClient();
        await AuthorizeAsync(host, client);

        host.AppRuntime.SetRunning("claude", true);
        using var allowed = await client.PostAsync("/api/apps/claude/force-close", content: null);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        await AssertJsonAsync(
            allowed,
            ("id", "claude"),
            ("running", false),
            ("outcome", "forceClosed"));
        Assert.Equal(1, host.AppRuntime.ForceTerminateCount);

        using var already = await client.PostAsync("/api/apps/claude/force-close", content: null);
        Assert.Equal(HttpStatusCode.OK, already.StatusCode);
        await AssertJsonAsync(
            already,
            ("id", "claude"),
            ("running", false),
            ("outcome", "alreadyStopped"));

        host.AppRuntime.SetRunning("obs", true);
        using var obs = await client.PostAsync("/api/apps/obs/force-close", content: null);
        Assert.Equal(HttpStatusCode.Forbidden, obs.StatusCode);
        using var obsBody = JsonDocument.Parse(await obs.Content.ReadAsStringAsync());
        Assert.Equal("force_close_not_allowed", obsBody.RootElement.GetProperty("error").GetString());
        Assert.Equal(1, host.AppRuntime.ForceTerminateCount);
        Assert.True(host.AppRuntime.IsRunning(TestApps.Create().Apps.Single(app => app.Id == "obs")));
    }

    [Fact]
    public async Task UnknownAppId_Returns404ForAllOperations()
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateClient();
        await AuthorizeAsync(host, client);

        var paths = new[]
        {
            "/api/apps/unknown/launch",
            "/api/apps/unknown/close",
            "/api/apps/unknown/force-close",
        };

        foreach (var path in paths)
        {
            using var response = await client.PostAsync(path, content: null);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("app_not_found", body.RootElement.GetProperty("error").GetString());
        }

        Assert.Equal(0, host.AppRuntime.StartCount);
        Assert.Equal(0, host.AppRuntime.GracefulCloseCount);
        Assert.Equal(0, host.AppRuntime.ForceTerminateCount);
    }

    private static async Task AuthorizeAsync(ApiTestHost host, HttpClient client)
    {
        var code = host.Pairing.GenerateCode().DisplayCode!;
        using var response = await client.PostAsJsonAsync("/api/pair", new { code, deviceName = "Test client" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var token = document.RootElement.GetProperty("token").GetString();
        Assert.False(string.IsNullOrEmpty(token));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
    }

    private static async Task AssertJsonAsync(
        HttpResponseMessage response,
        params (string Property, object Expected)[] expected)
    {
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        foreach (var (property, value) in expected)
        {
            var element = document.RootElement.GetProperty(property);
            if (value is bool boolean)
            {
                Assert.Equal(boolean, element.GetBoolean());
            }
            else if (value is string text)
            {
                Assert.Equal(text, element.GetString());
            }
            else
            {
                Assert.Equal(value, element.GetRawText());
            }
        }
    }
}
