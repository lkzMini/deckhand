using Deckhand.Core.Devices;
using Deckhand.Core.Pairing;

namespace Deckhand.Tests;

public sealed class PairingServiceTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly ManualTimeProvider _time = new();
    private readonly DeviceStore _devices;
    private readonly PairingService _pairing;

    public PairingServiceTests()
    {
        _devices = new DeviceStore(Path.Combine(_temp.Path, "devices.json"), _time);
        _pairing = new PairingService(_devices, _time);
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void GenerateCode_ProducesShortLivedEightCharacterCode()
    {
        var snapshot = _pairing.GenerateCode();

        Assert.Equal(PairingCodeState.Active, snapshot.State);
        Assert.NotNull(snapshot.DisplayCode);
        Assert.Matches("^[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}$", snapshot.DisplayCode);
        Assert.Equal(0, snapshot.FailedAttempts);
        Assert.Equal(5, snapshot.MaxFailedAttempts);
        Assert.Equal(5, snapshot.RemainingAttempts);
        Assert.Equal(_time.GetUtcNow() + PairingService.CodeLifetime, snapshot.ExpiresAtUtc);
    }

    [Fact]
    public void Pair_WithValidCode_SucceedsOnce_AndConsumesCode()
    {
        var code = _pairing.GenerateCode().DisplayCode!;

        var first = _pairing.Pair(code.Replace("-", string.Empty).ToLowerInvariant(), "  Pixel 8  ");

        Assert.True(first.Success);
        Assert.False(string.IsNullOrEmpty(first.Token));
        Assert.Equal(PairingFailure.None, first.Failure);
        Assert.NotNull(first.Device);
        Assert.Equal("Pixel 8", first.Device.Name);
        Assert.Equal(1, _devices.DeviceCount);
        Assert.NotNull(_devices.Authenticate(first.Token!));

        var snapshot = _pairing.GetSnapshot();
        Assert.Equal(PairingCodeState.Consumed, snapshot.State);
        Assert.Null(snapshot.DisplayCode);

        var second = _pairing.Pair(code, "Second device");
        Assert.False(second.Success);
        Assert.Equal(PairingFailure.NoActiveCode, second.Failure);
        Assert.Equal(1, _devices.DeviceCount);
    }

    [Fact]
    public void Pair_WithWrongCode_CountsFailure_AndLeavesCodeUsableBeforeLimit()
    {
        var code = _pairing.GenerateCode().DisplayCode!;
        var wrongCode = MakeWrongCode(code);

        for (var attempt = 1; attempt <= 4; attempt++)
        {
            var failed = _pairing.Pair(wrongCode, "Pixel 8");
            Assert.False(failed.Success);
            Assert.Equal(PairingFailure.InvalidCode, failed.Failure);

            var snapshot = _pairing.GetSnapshot();
            Assert.Equal(PairingCodeState.Active, snapshot.State);
            Assert.Equal(attempt, snapshot.FailedAttempts);
            Assert.Equal(5 - attempt, snapshot.RemainingAttempts);
            Assert.Equal(code, snapshot.DisplayCode);
        }

        var success = _pairing.Pair(code, "Pixel 8");
        Assert.True(success.Success);
        Assert.Equal(0, _pairing.GetSnapshot().FailedAttempts);
        Assert.Equal(1, _devices.DeviceCount);
    }

    [Fact]
    public void Pair_InvalidatesCode_AfterFiveFailedAttempts()
    {
        var code = _pairing.GenerateCode().DisplayCode!;
        var wrongCode = MakeWrongCode(code);

        for (var attempt = 1; attempt <= 4; attempt++)
        {
            Assert.Equal(PairingFailure.InvalidCode, _pairing.Pair(wrongCode, "Pixel 8").Failure);
        }

        var fifth = _pairing.Pair(wrongCode, "Pixel 8");
        Assert.False(fifth.Success);
        Assert.Equal(PairingFailure.CodeInvalidated, fifth.Failure);

        var snapshot = _pairing.GetSnapshot();
        Assert.Equal(PairingCodeState.Invalidated, snapshot.State);
        Assert.Null(snapshot.DisplayCode);
        Assert.Equal(5, snapshot.FailedAttempts);
        Assert.Equal(0, snapshot.RemainingAttempts);

        // Even the correct code must not work after invalidation.
        var correct = _pairing.Pair(code, "Pixel 8");
        Assert.False(correct.Success);
        Assert.Equal(PairingFailure.CodeInvalidated, correct.Failure);
        Assert.Equal(0, _devices.DeviceCount);

        // A new code starts fresh.
        var newCode = _pairing.GenerateCode().DisplayCode!;
        var afterNewCode = _pairing.GetSnapshot();
        Assert.Equal(PairingCodeState.Active, afterNewCode.State);
        Assert.Equal(0, afterNewCode.FailedAttempts);
        Assert.True(_pairing.Pair(newCode, "Pixel 8").Success);
    }

    [Fact]
    public void Pair_FailsAfterExpiry_AndNewCodeWorks()
    {
        var code = _pairing.GenerateCode().DisplayCode!;

        _time.Advance(PairingService.CodeLifetime - TimeSpan.FromSeconds(1));
        Assert.Equal(PairingCodeState.Active, _pairing.GetSnapshot().State);

        _time.Advance(TimeSpan.FromSeconds(1));
        var expired = _pairing.GetSnapshot();
        Assert.Equal(PairingCodeState.Expired, expired.State);
        Assert.Null(expired.DisplayCode);

        var outcome = _pairing.Pair(code, "Pixel 8");
        Assert.False(outcome.Success);
        Assert.Equal(PairingFailure.CodeExpired, outcome.Failure);
        Assert.Equal(0, _devices.DeviceCount);

        var newCode = _pairing.GenerateCode().DisplayCode!;
        Assert.True(_pairing.Pair(newCode, "Pixel 8").Success);
    }

    [Fact]
    public void GenerateCode_ReplacesPreviousCode_AndResetsFailedAttempts()
    {
        var firstCode = _pairing.GenerateCode().DisplayCode!;
        Assert.Equal(PairingFailure.InvalidCode, _pairing.Pair(MakeWrongCode(firstCode), "Pixel 8").Failure);
        Assert.Equal(1, _pairing.GetSnapshot().FailedAttempts);

        var secondCode = _pairing.GenerateCode().DisplayCode!;
        var snapshot = _pairing.GetSnapshot();
        Assert.Equal(PairingCodeState.Active, snapshot.State);
        Assert.Equal(0, snapshot.FailedAttempts);

        Assert.Equal(PairingFailure.InvalidCode, _pairing.Pair(firstCode, "Pixel 8").Failure);
        Assert.Equal(1, _pairing.GetSnapshot().FailedAttempts);

        Assert.True(_pairing.Pair(secondCode, "Pixel 8").Success);
    }

    [Fact]
    public void Pair_RejectsInvalidDeviceNames_WithoutCountingAttemptOrConsumingCode()
    {
        var code = _pairing.GenerateCode().DisplayCode!;
        string?[] invalidNames = [null, string.Empty, "   ", new string('a', 65), "bad\nname", "bad\tname"];

        foreach (var invalidName in invalidNames)
        {
            var outcome = _pairing.Pair(code, invalidName);
            Assert.False(outcome.Success);
            Assert.Equal(PairingFailure.InvalidDeviceName, outcome.Failure);

            var snapshot = _pairing.GetSnapshot();
            Assert.Equal(PairingCodeState.Active, snapshot.State);
            Assert.Equal(0, snapshot.FailedAttempts);
        }

        Assert.Equal(0, _devices.DeviceCount);
        Assert.True(_pairing.Pair(code, new string('a', 64)).Success);
    }

    [Fact]
    public void ClearCode_RemovesActiveCode()
    {
        var code = _pairing.GenerateCode().DisplayCode!;

        _pairing.ClearCode();

        Assert.Equal(PairingCodeState.None, _pairing.GetSnapshot().State);
        var outcome = _pairing.Pair(code, "Pixel 8");
        Assert.False(outcome.Success);
        Assert.Equal(PairingFailure.NoActiveCode, outcome.Failure);
    }

    private static string MakeWrongCode(string displayCode)
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var replacement = alphabet[(alphabet.IndexOf(displayCode[0]) + 1) % alphabet.Length];
        return replacement + displayCode[1..];
    }
}
