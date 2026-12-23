using Deckhand.Core.Apps;
using Deckhand.Core.Obs;

namespace Deckhand.Tests;

public sealed class AppManagerTests
{
    [Fact]
    public void GetApps_ReportsRunningStateAndPolicy()
    {
        var runtime = new FakeAppRuntime();
        runtime.SetRunning("whatsapp", true);
        runtime.SetRunning("obs", true);
        var manager = CreateManager(runtime);

        var apps = manager.GetApps();

        Assert.Equal(["claude", "whatsapp", "discord", "obs"], apps.Select(app => app.Id));
        Assert.False(apps.Single(app => app.Id == "claude").Running);
        Assert.True(apps.Single(app => app.Id == "whatsapp").Running);
        Assert.Equal(AppCloseBehavior.MinimizeToTray, apps.Single(app => app.Id == "claude").CloseBehavior);
        Assert.True(apps.Single(app => app.Id == "claude").ForceCloseAllowed);
        Assert.Equal(AppCloseBehavior.GracefulOnly, apps.Single(app => app.Id == "obs").CloseBehavior);
        Assert.False(apps.Single(app => app.Id == "obs").ForceCloseAllowed);
    }

    [Fact]
    public async Task Launch_StoppedApp_StartsOnce()
    {
        var runtime = new FakeAppRuntime();
        var manager = CreateManager(runtime);

        var result = await manager.LaunchAsync("claude");

        Assert.Equal(AppLaunchOutcome.Started, result.Outcome);
        Assert.True(result.Running);
        Assert.Equal(1, runtime.StartCount);
        Assert.Equal(0, runtime.ActivationCount);
    }

    [Fact]
    public async Task Launch_RunningApp_OnlyReportsBroughtToFrontAfterForegroundVerification()
    {
        var runtime = new FakeAppRuntime();
        runtime.SetRunning("claude", true);
        var manager = CreateManager(runtime);

        var result = await manager.LaunchAsync("claude");

        Assert.Equal(AppLaunchOutcome.BroughtToFront, result.Outcome);
        Assert.True(result.Running);
        Assert.Equal(0, runtime.StartCount);
        Assert.Equal(0, runtime.ActivationCount);
    }

    [Fact]
    public async Task Launch_RunningApp_BlockedForeground_ReportsAlreadyRunningAndNeverStartsSecondInstance()
    {
        var runtime = new FakeAppRuntime();
        runtime.SetRunning("claude", true);
        runtime.BringToFrontSetsForeground = false;
        runtime.ActivationSetsForeground = false;
        var manager = CreateManager(runtime);

        var result = await manager.LaunchAsync("claude");

        Assert.Equal(AppLaunchOutcome.AlreadyRunning, result.Outcome);
        Assert.True(result.Running);
        Assert.Equal(0, runtime.StartCount);
        Assert.Equal(1, runtime.ActivationCount);
        Assert.DoesNotContain(runtime.Calls, call => call.StartsWith("start:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Launch_RunningTrayApp_UsesActivationToSurfaceExistingInstance()
    {
        var runtime = new FakeAppRuntime();
        runtime.SetRunning("discord", true);
        runtime.BringToFrontSetsForeground = false;
        runtime.ActivationSetsForeground = true;
        var manager = CreateManager(runtime);

        var result = await manager.LaunchAsync("discord");

        Assert.Equal(AppLaunchOutcome.BroughtToFront, result.Outcome);
        Assert.Equal(1, runtime.ActivationCount);
        Assert.Equal(0, runtime.StartCount);
    }

    [Fact]
    public async Task Launch_RunningOBS_NeverActivatesOrStartsSecondInstance()
    {
        var runtime = new FakeAppRuntime();
        runtime.SetRunning("obs", true);
        runtime.BringToFrontSetsForeground = false;
        var manager = CreateManager(runtime);

        var result = await manager.LaunchAsync("obs");

        Assert.Equal(AppLaunchOutcome.AlreadyRunning, result.Outcome);
        Assert.True(result.Running);
        Assert.Equal(0, runtime.ActivationCount);
        Assert.Equal(0, runtime.StartCount);
    }

    [Fact]
    public async Task Launch_StartFailure_ReturnsSanitizedLaunchFailed()
    {
        var runtime = new FakeAppRuntime
        {
            StartException = new InvalidOperationException("secret path C:\\private\\app.exe failed"),
        };
        var manager = CreateManager(runtime);

        var error = await Assert.ThrowsAsync<AppOperationException>(() => manager.LaunchAsync("claude"));

        Assert.Equal("launch_failed", error.ErrorCode);
        Assert.Equal("The app could not be launched.", error.Message);
        Assert.DoesNotContain("secret", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Launch_AppThatNeverStarts_ReturnsLaunchFailed()
    {
        var runtime = new FakeAppRuntime { StartsOnStart = false };
        var manager = CreateManager(runtime);

        var error = await Assert.ThrowsAsync<AppOperationException>(() => manager.LaunchAsync("claude"));

        Assert.Equal("launch_failed", error.ErrorCode);
    }

    [Fact]
    public async Task Launch_UnknownApp_ThrowsNotFound()
    {
        var manager = CreateManager(new FakeAppRuntime());

        await Assert.ThrowsAsync<AppNotFoundException>(() => manager.LaunchAsync("unknown"));
    }

    [Fact]
    public async Task Close_AlreadyStopped_ReturnsAlreadyStoppedWithoutActions()
    {
        var runtime = new FakeAppRuntime();
        var manager = CreateManager(runtime);

        var result = await manager.CloseAsync("claude");

        Assert.Equal(AppCloseOutcome.AlreadyStopped, result.Outcome);
        Assert.False(result.Running);
        Assert.Equal(0, runtime.GracefulCloseCount);
        Assert.Equal(0, runtime.ForceTerminateCount);
    }

    [Fact]
    public async Task Close_HiddenMinimizeToTrayApp_ReturnsRunningInTrayWithoutSendingClose()
    {
        var runtime = new FakeAppRuntime();
        runtime.SetRunning("whatsapp", true);
        runtime.SetVisibleWindow("whatsapp", false);
        var manager = CreateManager(runtime);

        var result = await manager.CloseAsync("whatsapp");

        Assert.Equal(AppCloseOutcome.RunningInTray, result.Outcome);
        Assert.True(result.Running);
        Assert.Equal(0, runtime.GracefulCloseCount);
        Assert.Equal(0, runtime.ForceTerminateCount);
    }

    [Fact]
    public async Task Close_VisibleAppThatExits_ReturnsClosedGracefully()
    {
        var runtime = new FakeAppRuntime();
        runtime.SetRunning("claude", true);
        runtime.ExitsOnGracefulClose = true;
        var manager = CreateManager(runtime);

        var result = await manager.CloseAsync("claude");

        Assert.Equal(AppCloseOutcome.Closed, result.Outcome);
        Assert.False(result.Running);
        Assert.Equal(1, runtime.GracefulCloseCount);
        Assert.Equal(0, runtime.ForceTerminateCount);
    }

    [Fact]
    public async Task Close_VisibleMinimizeToTrayAppThatStaysOpen_ReturnsRunningInTrayAndNeverForces()
    {
        var runtime = new FakeAppRuntime();
        runtime.SetRunning("discord", true);
        runtime.ExitsOnGracefulClose = false;
        var manager = CreateManager(runtime);

        var result = await manager.CloseAsync("discord");

        Assert.Equal(AppCloseOutcome.RunningInTray, result.Outcome);
        Assert.True(result.Running);
        Assert.Equal(1, runtime.GracefulCloseCount);
        Assert.Equal(0, runtime.ForceTerminateCount);
    }

    [Fact]
    public async Task Close_OBS_StaysGracefulOnlyAndReturnsStillRunningWhenWindowRemains()
    {
        var runtime = new FakeAppRuntime();
        runtime.SetRunning("obs", true);
        runtime.ExitsOnGracefulClose = false;
        var manager = CreateManager(runtime);

        var result = await manager.CloseAsync("obs");

        Assert.Equal(AppCloseOutcome.StillRunning, result.Outcome);
        Assert.True(result.Running);
        Assert.Equal(1, runtime.GracefulCloseCount);
        Assert.Equal(0, runtime.ForceTerminateCount);
    }

    [Fact]
    public async Task Close_WhenNoMainWindowCanReceiveClose_ReportsStillRunningForOBS()
    {
        var runtime = new FakeAppRuntime();
        runtime.SetRunning("obs", true);
        runtime.CanSendGracefulClose = false;
        var manager = CreateManager(runtime);

        var result = await manager.CloseAsync("obs");

        Assert.Equal(AppCloseOutcome.StillRunning, result.Outcome);
        Assert.True(result.Running);
        Assert.Equal(0, runtime.ForceTerminateCount);
    }

    [Fact]
    public async Task Close_UnknownApp_ThrowsNotFound()
    {
        var manager = CreateManager(new FakeAppRuntime());

        await Assert.ThrowsAsync<AppNotFoundException>(() => manager.CloseAsync("unknown"));
    }

    [Fact]
    public async Task ForceClose_AllowedApp_Terminates()
    {
        var runtime = new FakeAppRuntime();
        runtime.SetRunning("claude", true);
        var manager = CreateManager(runtime);

        var result = await manager.ForceCloseAsync("claude");

        Assert.Equal(AppForceCloseOutcome.ForceClosed, result.Outcome);
        Assert.False(result.Running);
        Assert.Equal(1, runtime.ForceTerminateCount);
    }

    [Fact]
    public async Task ForceClose_AlreadyStopped_ReturnsAlreadyStoppedWithoutTerminating()
    {
        var runtime = new FakeAppRuntime();
        var manager = CreateManager(runtime);

        var result = await manager.ForceCloseAsync("claude");

        Assert.Equal(AppForceCloseOutcome.AlreadyStopped, result.Outcome);
        Assert.False(result.Running);
        Assert.Equal(0, runtime.ForceTerminateCount);
    }

    [Fact]
    public async Task ForceClose_OBS_IsAlwaysRejectedAndNeverTerminates()
    {
        var runtime = new FakeAppRuntime();
        runtime.SetRunning("obs", true);
        var manager = CreateManager(runtime);

        await Assert.ThrowsAsync<ForceCloseNotAllowedException>(() => manager.ForceCloseAsync("obs"));

        Assert.Equal(0, runtime.ForceTerminateCount);
        Assert.True(runtime.IsRunning(TestApps.Create().Apps.Single(app => app.Id == "obs")));

        // Even a hand-built definition cannot enable OBS force close at runtime.
        var unsafeObs = new AppDefinition
        {
            Id = "obs",
            Name = "OBS Studio",
            Launch = TestApps.Create().Apps.Single(app => app.Id == "obs").Launch,
            CloseBehavior = AppCloseBehavior.GracefulExit,
            AllowForceClose = true,
        };
        var unsafeManager = CreateManager(runtime, [unsafeObs]);
        await Assert.ThrowsAsync<ForceCloseNotAllowedException>(() => unsafeManager.ForceCloseAsync("obs"));
        Assert.Equal(0, runtime.ForceTerminateCount);
    }

    [Fact]
    public async Task ForceClose_AppWithoutForcePermission_IsRejected()
    {
        var runtime = new FakeAppRuntime();
        runtime.SetRunning("claude", true);
        var restricted = TestApps.Create().Apps
            .Select(app => app.Id == "claude" ? app with { AllowForceClose = false } : app)
            .ToList();
        var manager = CreateManager(runtime, restricted);

        await Assert.ThrowsAsync<ForceCloseNotAllowedException>(() => manager.ForceCloseAsync("claude"));

        Assert.Equal(0, runtime.ForceTerminateCount);
    }

    [Fact]
    public async Task ForceClose_WhenTerminationDoesNotStopApp_ReturnsForceCloseFailed()
    {
        var runtime = new FakeAppRuntime();
        runtime.SetRunning("claude", true);
        runtime.ForceTerminates = false;
        var manager = CreateManager(runtime);

        var error = await Assert.ThrowsAsync<AppOperationException>(() => manager.ForceCloseAsync("claude"));

        Assert.Equal("force_close_failed", error.ErrorCode);
    }

    [Fact]
    public async Task ForceClose_UnknownApp_ThrowsNotFound()
    {
        var manager = CreateManager(new FakeAppRuntime());

        await Assert.ThrowsAsync<AppNotFoundException>(() => manager.ForceCloseAsync("unknown"));
    }

    [Theory]
    [InlineData(ObsActivity.Streaming)]
    [InlineData(ObsActivity.Recording)]
    [InlineData(ObsActivity.ReplayBufferActive)]
    [InlineData(ObsActivity.VirtualCameraActive)]
    [InlineData(ObsActivity.Unverified)]
    public async Task Close_Obs_RefusedUnlessVerifiedIdle(ObsActivity activity)
    {
        var runtime = new FakeAppRuntime();
        runtime.SetRunning("obs", true);
        var manager = CreateManager(runtime, activity: activity);

        var error = await Assert.ThrowsAsync<ObsBusyException>(() => manager.CloseAsync("obs"));

        Assert.Equal(activity, error.Activity);
        Assert.Equal(0, runtime.GracefulCloseCount);
        Assert.Equal(0, runtime.ForceTerminateCount);
    }

    [Fact]
    public async Task Close_OtherApps_DoNotDependOnObs()
    {
        var runtime = new FakeAppRuntime();
        runtime.SetRunning("discord", true);
        var manager = CreateManager(runtime, activity: ObsActivity.Streaming);

        Assert.Equal(AppCloseOutcome.Closed, (await manager.CloseAsync("discord")).Outcome);
    }

    [Fact]
    public async Task RenamedObsEntry_KeepsObsProtections()
    {
        var renamed = TestApps.Create().Apps.Single(app => app.Id == "obs") with
        {
            Id = "studio",
            CloseBehavior = AppCloseBehavior.GracefulExit,
            AllowForceClose = true,
        };
        var runtime = new FakeAppRuntime();
        runtime.SetRunning("studio", true);
        var manager = CreateManager(runtime, [renamed], ObsActivity.Recording);

        await Assert.ThrowsAsync<ForceCloseNotAllowedException>(() => manager.ForceCloseAsync("studio"));
        await Assert.ThrowsAsync<ObsBusyException>(() => manager.CloseAsync("studio"));
    }

    [Theory]
    [InlineData(@"C:\Test\Discord\app-1.0.9275\Discord.exe", true)]
    [InlineData(@"C:\Test\Discord\phoenix-2.0.101989\discord.exe", true)]
    [InlineData(@"C:\Test\Discord\Discord.exe", false)]
    [InlineData(@"C:\Test\Discord\app-1.0.9275\modules\Discord.exe", false)]
    [InlineData(@"C:\Test\Discord\app-1.0.9275\Update.exe", false)]
    [InlineData(@"C:\Test\DiscordOther\app-1.0.0\Discord.exe", false)]
    public void SquirrelMatcher_AcceptsOnlyTheAppInAVersionFolder(string path, bool expected)
    {
        var discord = TestApps.Create().Apps.Single(app => app.Id == "discord");

        Assert.Equal(expected, SquirrelProcessMatcher.Matches(discord.Launch, path));
    }

    private static AppManager CreateManager(
        FakeAppRuntime runtime,
        IReadOnlyList<AppDefinition>? apps = null,
        ObsActivity activity = ObsActivity.Idle) =>
        new(
            apps ?? TestApps.Create().Apps,
            runtime,
            _ => Task.FromResult(activity),
            static (_, _) => Task.CompletedTask);

    [Fact]
    public async Task Actions_LaunchEveryTimeAndAreNeverTrackedOrClosed()
    {
        var runtime = new FakeAppRuntime();
        var action = new AppDefinition
        {
            Id = "videos",
            Name = "Videos",
            Launch = new AppLaunchDefinition { Type = AppLaunchKind.Folder, Path = @"C:\Videos" },
        };
        var manager = new AppManager([action], runtime, _ => Task.FromResult(ObsActivity.NotRunning));

        Assert.Equal(AppKind.Action, Assert.Single(manager.GetApps()).Kind);
        var launched = await manager.LaunchAsync("videos");
        Assert.Equal((AppLaunchOutcome.Started, false), (launched.Outcome, launched.Running));
        Assert.Equal(AppCloseOutcome.AlreadyStopped, (await manager.CloseAsync("videos")).Outcome);
        await Assert.ThrowsAsync<ForceCloseNotAllowedException>(() => manager.ForceCloseAsync("videos"));

        manager.Replace([]);
        await Assert.ThrowsAsync<AppNotFoundException>(() => manager.LaunchAsync("videos"));
    }

}
