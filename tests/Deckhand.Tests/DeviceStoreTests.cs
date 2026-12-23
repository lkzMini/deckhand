using System.Text;
using System.Text.Json;
using Deckhand.Core.Devices;
using Deckhand.Core.Security;

namespace Deckhand.Tests;

public sealed class DeviceStoreTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly ManualTimeProvider _time = new();
    private readonly string _devicesPath;

    public DeviceStoreTests()
    {
        _devicesPath = Path.Combine(_temp.Path, "devices.json");
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void AddDevice_PersistsOnlyTokenHash_AndTokenAuthenticatesAfterReload()
    {
        var store = new DeviceStore(_devicesPath, _time);

        var registration = store.AddDevice("Pixel 8");

        Assert.Matches("^[A-Za-z0-9_-]{43}$", registration.Token);
        Assert.Equal("Pixel 8", registration.Device.Name);
        Assert.Null(registration.Device.LastUsedAtUtc);

        var json = File.ReadAllText(_devicesPath);
        Assert.DoesNotContain(registration.Token, json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"token\":", json, StringComparison.OrdinalIgnoreCase);

        using (var document = JsonDocument.Parse(json))
        {
            var stored = document.RootElement.GetProperty("devices")[0];
            var storedHash = stored.GetProperty("tokenHash").GetString();
            Assert.Equal(TokenGenerator.HashToken(registration.Token), storedHash);
            Assert.Equal(32, Convert.FromBase64String(storedHash!).Length);
            Assert.False(stored.TryGetProperty("token", out _));
        }

        var reloaded = new DeviceStore(_devicesPath, _time);
        var authenticated = reloaded.Authenticate(registration.Token);

        Assert.NotNull(authenticated);
        Assert.Equal(registration.Device.Id, authenticated.Id);
        Assert.Equal("Pixel 8", authenticated.Name);
        Assert.Null(reloaded.Authenticate(registration.Token + "x"));
        Assert.Null(reloaded.Authenticate(TokenGenerator.CreateToken()));
        Assert.Null(reloaded.Authenticate(string.Empty));
    }

    [Fact]
    public void AddDevice_GeneratesUniqueIdsAndTokens()
    {
        var store = new DeviceStore(_devicesPath, _time);

        var first = store.AddDevice("Pixel 8");
        var second = store.AddDevice("Pixel 8");

        Assert.NotEqual(first.Token, second.Token);
        Assert.NotEqual(first.Device.Id, second.Device.Id);
        Assert.Equal(2, store.DeviceCount);
        Assert.NotSame(store.Authenticate(first.Token), store.Authenticate(second.Token));
    }

    [Fact]
    public void Authenticate_UpdatesLastUsed_AtMostOncePerMinute_AndPersistsIt()
    {
        var store = new DeviceStore(_devicesPath, _time);
        var registration = store.AddDevice("Pixel 8");
        var pairedAt = _time.GetUtcNow();

        var firstUse = store.Authenticate(registration.Token);
        Assert.NotNull(firstUse);
        Assert.Equal(pairedAt, firstUse.LastUsedAtUtc);

        _time.Advance(TimeSpan.FromSeconds(30));
        var secondUse = store.Authenticate(registration.Token);
        Assert.Equal(pairedAt, secondUse!.LastUsedAtUtc);

        _time.Advance(TimeSpan.FromSeconds(31));
        var thirdUse = store.Authenticate(registration.Token);
        var expected = pairedAt.AddSeconds(61);
        Assert.Equal(expected, thirdUse!.LastUsedAtUtc);

        var reloaded = new DeviceStore(_devicesPath, _time);
        var info = Assert.Single(reloaded.ListDevices());
        Assert.Equal(expected, info.LastUsedAtUtc);
    }

    [Fact]
    public void Revoke_RemovesDevice_PersistsRemoval_AndInvalidatesToken()
    {
        var store = new DeviceStore(_devicesPath, _time);
        var registration = store.AddDevice("Pixel 8");
        Assert.NotNull(store.Authenticate(registration.Token));

        Assert.True(store.Revoke(registration.Device.Id));
        Assert.False(store.Revoke(registration.Device.Id));

        Assert.Equal(0, store.DeviceCount);
        Assert.Empty(store.ListDevices());
        Assert.Null(store.Authenticate(registration.Token));

        var reloaded = new DeviceStore(_devicesPath, _time);
        Assert.Equal(0, reloaded.DeviceCount);
        Assert.Null(reloaded.Authenticate(registration.Token));
        Assert.DoesNotContain(TokenGenerator.HashToken(registration.Token), File.ReadAllText(_devicesPath));
    }

    [Fact]
    public void EmptyStore_StartsEmpty_AndCreatesFileOnFirstAdd()
    {
        Assert.False(File.Exists(_devicesPath));
        var store = new DeviceStore(_devicesPath, _time);
        Assert.Equal(0, store.DeviceCount);
        Assert.Empty(store.ListDevices());
        Assert.Null(store.Authenticate("anything"));

        store.AddDevice("Pixel 8");
        Assert.True(File.Exists(_devicesPath));
        Assert.Empty(Directory.GetFiles(_temp.Path, "*.tmp"));
    }

    [Fact]
    public void Load_RejectsInvalidDevicesFiles()
    {
        var invalidDocuments = new[]
        {
            "{ not json",
            """{"version":99,"devices":[]}""",
            """{"version":1,"devices":null}""",
            """{"version":1,"devices":[{"id":"x","name":"Pixel","tokenHash":"AAAA","createdAtUtc":"2026-01-01T00:00:00+00:00"}]}""",
            """{"version":1,"devices":[{"id":"","name":"Pixel","tokenHash":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=","createdAtUtc":"2026-01-01T00:00:00+00:00"}]}""",
            """
            {"version":1,"devices":[
              {"id":"a","name":"One","tokenHash":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=","createdAtUtc":"2026-01-01T00:00:00+00:00"},
              {"id":"a","name":"Two","tokenHash":"BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB=","createdAtUtc":"2026-01-01T00:00:00+00:00"}
            ]}
            """,
        };

        foreach (var document in invalidDocuments)
        {
            File.WriteAllText(_devicesPath, document, Encoding.UTF8);
            Assert.Throws<InvalidDataException>(() => new DeviceStore(_devicesPath, _time));
        }
    }
}
