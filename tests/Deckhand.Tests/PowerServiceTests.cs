using Deckhand.Core.Apps;
using Deckhand.Core.Obs;
using Deckhand.Core.Power;

namespace Deckhand.Tests;

public sealed class PowerServiceTests
{
    private readonly FakePowerRuntime _runtime = new();
    private readonly ManualDelay _delay = new();
    private readonly ManualTimeProvider _time = new();
    private readonly PowerService _power;
    private ObsActivity _obs = ObsActivity.Idle;
    private bool _installing;

    public PowerServiceTests() =>
        _power = new PowerService(_runtime, _ => Task.FromResult(_obs), () => _installing, _time, _delay.WaitAsync);

    [Fact]
    public async Task Lock_IsImmediateEvenWhileObsIsBusy()
    {
        _obs = ObsActivity.Streaming;

        await _power.RequestAsync(PowerAction.Lock);

        Assert.Equal([PowerAction.Lock], _runtime.Executed);
        Assert.Null(_power.GetState().Pending);
    }

    [Theory]
    [InlineData(PowerAction.Restart)]
    [InlineData(PowerAction.ShutDown)]
    public async Task RestartAndShutdown_WaitForTheCancelWindow(PowerAction action)
    {
        var state = await _power.RequestAsync(action);

        Assert.Equal(_time.GetUtcNow() + PowerService.CancelWindow, state.Pending!.ExecuteAtUtc);
        Assert.Empty(_runtime.Executed);
        _delay.Elapse();
        await _power.Countdown;
        Assert.Equal(PowerService.CancelWindow, _delay.Requested);
        Assert.Equal([action], _runtime.Executed);
        Assert.Null(_power.GetState().Pending);
    }

    [Fact]
    public async Task Cancel_PreventsTheAction()
    {
        await _power.RequestAsync(PowerAction.ShutDown);

        Assert.True(_power.Cancel());
        Assert.False(_power.Cancel());
        _delay.Elapse();
        await _power.Countdown;

        Assert.Empty(_runtime.Executed);
        Assert.Null(_power.GetState().Pending);
    }

    [Fact]
    public async Task SecondAction_IsRefusedWhileOneIsPending()
    {
        await _power.RequestAsync(PowerAction.Restart);

        var error = await Assert.ThrowsAsync<PowerOperationException>(() => _power.RequestAsync(PowerAction.ShutDown));

        Assert.Equal("power_action_pending", error.ErrorCode);
        Assert.Equal(PowerAction.Restart, _power.GetState().Pending!.Action);
    }

    [Theory]
    [InlineData(ObsActivity.Streaming)]
    [InlineData(ObsActivity.Recording)]
    [InlineData(ObsActivity.ReplayBufferActive)]
    [InlineData(ObsActivity.VirtualCameraActive)]
    [InlineData(ObsActivity.Unverified)]
    public async Task BusyObs_BlocksSleepRestartAndShutdown(ObsActivity activity)
    {
        _obs = activity;

        foreach (var action in new[] { PowerAction.Sleep, PowerAction.Restart, PowerAction.ShutDown })
        {
            await Assert.ThrowsAsync<ObsBusyException>(() => _power.RequestAsync(action));
        }

        Assert.Null(_power.GetState().Pending);
    }

    [Fact]
    public async Task ObsStartedDuringTheWindow_StopsTheAction()
    {
        await _power.RequestAsync(PowerAction.Restart);
        _obs = ObsActivity.Recording;

        _delay.Elapse();
        await _power.Countdown;

        Assert.Empty(_runtime.Executed);
        Assert.Equal(new PowerFailure(PowerAction.Restart, "obs_recording"), _power.GetState().LastFailure);
    }

    [Fact]
    public async Task RunningUpgrade_BlocksAtBothChecks()
    {
        _installing = true;
        var error = await Assert.ThrowsAsync<PowerOperationException>(() => _power.RequestAsync(PowerAction.Sleep));
        Assert.Equal("upgrade_running", error.ErrorCode);

        _installing = false;
        await _power.RequestAsync(PowerAction.ShutDown);
        _installing = true;
        _delay.Elapse();
        await _power.Countdown;

        Assert.Empty(_runtime.Executed);
        Assert.Equal("upgrade_running", _power.GetState().LastFailure!.ErrorCode);
    }

    [Fact]
    public async Task WindowsRefusal_IsReported()
    {
        _runtime.Failure = new InvalidOperationException("internal detail");
        await _power.RequestAsync(PowerAction.Sleep);
        _delay.Elapse();
        await _power.Countdown;

        Assert.Equal("power_failed", _power.GetState().LastFailure!.ErrorCode);
    }
}
