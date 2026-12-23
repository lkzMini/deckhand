using System.Net;
using System.Text.Json;

namespace Deckhand.Tests;

[Collection("api")]
public sealed class IconApiTests
{
    [Fact]
    public async Task Icons_AreServedByIdToPairedDevicesOnly()
    {
        await using var host = new ApiTestHost();
        using var anonymous = host.CreateClient();
        using var client = host.CreateAuthorizedClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/apps/obs/icon")).StatusCode);
        var response = await client.GetAsync("/api/apps/obs/icon");
        Assert.Equal("image/png", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(new byte[] { 1, 2, 3 }, await response.Content.ReadAsByteArrayAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/apps/nope/icon")).StatusCode);

        using var list = JsonDocument.Parse(await client.GetStringAsync("/api/apps"));
        var obs = list.RootElement.GetProperty("apps").EnumerateArray().Single(app => app.GetProperty("id").GetString() == "obs");
        Assert.Equal("v1", obs.GetProperty("iconVersion").GetString());
    }
}
