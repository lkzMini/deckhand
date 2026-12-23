using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Deckhand.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ApiTestCollection
{
    public const string Name = "API integration";
}

[Collection(ApiTestCollection.Name)]
public sealed class ApiIntegrationTests
{
    [Fact]
    public async Task PairThenStatus_WithPinnedCertificate_WorksEndToEnd()
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateClient();
        var code = host.Pairing.GenerateCode().DisplayCode!;

        using var pairResponse = await client.PostAsJsonAsync(
            "/api/pair",
            new { code, deviceName = "Pixel 8" });

        Assert.Equal(HttpStatusCode.OK, pairResponse.StatusCode);
        Assert.Equal("application/json", pairResponse.Content.Headers.ContentType?.MediaType);

        using var pairDocument = JsonDocument.Parse(await pairResponse.Content.ReadAsStringAsync());
        var token = pairDocument.RootElement.GetProperty("token").GetString();
        var deviceId = pairDocument.RootElement.GetProperty("deviceId").GetString();
        var deviceName = pairDocument.RootElement.GetProperty("deviceName").GetString();
        Assert.False(string.IsNullOrEmpty(token));
        Assert.False(string.IsNullOrEmpty(deviceId));
        Assert.Equal("Pixel 8", deviceName);
        Assert.Equal(1, host.Devices.DeviceCount);

        // Pairing code is single-use.
        using var reuseResponse = await client.PostAsJsonAsync(
            "/api/pair",
            new { code, deviceName = "Another phone" });
        Assert.Equal(HttpStatusCode.Unauthorized, reuseResponse.StatusCode);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/status");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var statusResponse = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, statusResponse.StatusCode);
        using var statusDocument = JsonDocument.Parse(await statusResponse.Content.ReadAsStringAsync());
        var root = statusDocument.RootElement;
        Assert.Equal("ok", root.GetProperty("status").GetString());
        Assert.Equal("Deckhand Agent", root.GetProperty("agent").GetProperty("name").GetString());
        Assert.Equal("0.1.0-test", root.GetProperty("agent").GetProperty("version").GetString());
        Assert.Equal("Pixel 8", root.GetProperty("device").GetProperty("name").GetString());
        Assert.Equal(deviceId, root.GetProperty("device").GetProperty("id").GetString());
        Assert.Equal(host.Time.GetUtcNow(), root.GetProperty("serverTimeUtc").GetDateTimeOffset());
    }

    [Fact]
    public async Task Status_RejectsMissingMalformedAndUnknownTokens_WithJson401()
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateClient();
        using var unused = await client.GetAsync("/api/status");
        Assert.Equal(HttpStatusCode.Unauthorized, unused.StatusCode);

        var invalidHeaders = new (string? Scheme, string? Parameter)[]
        {
            (null, null),
            ("Bearer", null),
            ("Bearer", ""),
            ("Basic", "dXNlcjpwYXNz"),
            ("Bearer", "not-a-real-token"),
            ("Bearer", "token with spaces"),
        };

        foreach (var (scheme, parameter) in invalidHeaders)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/status");
            if (scheme is not null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue(scheme, parameter);
            }

            using var response = await client.SendAsync(request);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("unauthorized", body.RootElement.GetProperty("error").GetString());
        }
    }

    [Fact]
    public async Task RevokingDevice_ImmediatelyInvalidatesItsToken()
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateClient();
        var code = host.Pairing.GenerateCode().DisplayCode!;

        using var pairResponse = await client.PostAsJsonAsync(
            "/api/pair",
            new { code, deviceName = "Pixel 8" });
        using var pairDocument = JsonDocument.Parse(await pairResponse.Content.ReadAsStringAsync());
        var token = pairDocument.RootElement.GetProperty("token").GetString()!;
        var deviceId = pairDocument.RootElement.GetProperty("deviceId").GetString()!;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var before = await client.GetAsync("/api/status");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        Assert.True(host.Devices.Revoke(deviceId));

        using var after = await client.GetAsync("/api/status");
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    [Fact]
    public async Task Pairing_InvalidatesCodeAfterFiveFailures_AndRateLimitsRepeatedAttempts()
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateClient();
        var code = host.Pairing.GenerateCode().DisplayCode!;
        var wrongCode = code.StartsWith("AB", StringComparison.Ordinal) ? "BA" + code[2..] : "AB" + code[2..];

        for (var attempt = 1; attempt <= 5; attempt++)
        {
            using var response = await client.PostAsJsonAsync(
                "/api/pair",
                new { code = wrongCode, deviceName = "Pixel 8" });

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("invalid_code", body.RootElement.GetProperty("error").GetString());
        }

        Assert.Equal(0, host.Devices.DeviceCount);
        Assert.Equal(Core.Pairing.PairingCodeState.Invalidated, host.Pairing.GetSnapshot().State);

        using var sixthResponse = await client.PostAsJsonAsync(
            "/api/pair",
            new { code, deviceName = "Pixel 8" });
        Assert.Equal(HttpStatusCode.TooManyRequests, sixthResponse.StatusCode);
        Assert.NotNull(sixthResponse.Headers.RetryAfter);
        using var sixthBody = JsonDocument.Parse(await sixthResponse.Content.ReadAsStringAsync());
        Assert.Equal("rate_limited", sixthBody.RootElement.GetProperty("error").GetString());
        Assert.True(sixthBody.RootElement.GetProperty("retryAfterSeconds").GetInt32() >= 1);

        // After the rate-limit window passes, a new code can be paired.
        host.Time.Advance(Core.Pairing.PairingRateLimiter.Window + TimeSpan.FromSeconds(1));
        var freshCode = host.Pairing.GenerateCode().DisplayCode!;
        using var successResponse = await client.PostAsJsonAsync(
            "/api/pair",
            new { code = freshCode, deviceName = "Pixel 8" });
        Assert.Equal(HttpStatusCode.OK, successResponse.StatusCode);
    }

    [Fact]
    public async Task Pair_RejectsInvalidDeviceName_WithoutConsumingCode()
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateClient();
        var code = host.Pairing.GenerateCode().DisplayCode!;

        using var invalidResponse = await client.PostAsJsonAsync(
            "/api/pair",
            new { code, deviceName = "   " });
        Assert.Equal(HttpStatusCode.BadRequest, invalidResponse.StatusCode);
        using var invalidBody = JsonDocument.Parse(await invalidResponse.Content.ReadAsStringAsync());
        Assert.Equal("invalid_device_name", invalidBody.RootElement.GetProperty("error").GetString());
        Assert.Equal(0, host.Devices.DeviceCount);

        using var validResponse = await client.PostAsJsonAsync(
            "/api/pair",
            new { code, deviceName = "Pixel 8" });
        Assert.Equal(HttpStatusCode.OK, validResponse.StatusCode);
    }

    [Fact]
    public async Task Pair_WithUnknownCode_ReturnsGenericInvalidCode()
    {
        await using var host = new ApiTestHost();
        using var client = host.CreateClient();

        // No code was generated in the tray.
        using var response = await client.PostAsJsonAsync(
            "/api/pair",
            new { code = "ABCD-EFGH", deviceName = "Pixel 8" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("invalid_code", body.RootElement.GetProperty("error").GetString());
        Assert.Equal(0, host.Devices.DeviceCount);
    }
}
