using Deckhand.Core.Obs;
using Deckhand.Core.Winget;

namespace Deckhand.Tests;

public sealed class WingetTests
{
    internal const string SampleOutput =
        "   - \r   \\ \rName                                Id                              Version          Available\r\n"
        + "--------------------------------------------------------------------------------------------\r\n"
        + "7-Zip 26.04 (x64)                   7zip.7zip                       26.04            26.06\r\n"
        + "HWiNFO® 64                          REALiX.HWiNFO                   8.54             8.70\r\n"
        + "Ubisoft Connect                     Ubisoft.Connect                 < 175.4.0.13459  175.4.0.13459\r\n"
        + "3 upgrades available.\r\n"
        + "2 package(s) have version numbers that cannot be determined. Use --include-unknown to see all results.\r\n";

    private readonly FakeWingetRunner _runner = new() { ListOutput = SampleOutput };
    private readonly WingetService _winget;
    private ObsActivity _obs = ObsActivity.NotRunning;

    public WingetTests() =>
        _winget = new WingetService(_runner, _ => Task.FromResult(_obs), new ManualTimeProvider());

    [Fact]
    public void Parser_ReadsRealTable()
    {
        var packages = WingetParser.Parse(SampleOutput);

        Assert.Equal(
            [
                new WingetPackage("7zip.7zip", "7-Zip 26.04 (x64)", "26.04", "26.06"),
                new WingetPackage("REALiX.HWiNFO", "HWiNFO® 64", "8.54", "8.70"),
                new WingetPackage("Ubisoft.Connect", "Ubisoft Connect", "< 175.4.0.13459", "175.4.0.13459"),
            ],
            packages);
    }

    [Fact]
    public void Parser_ReadsTranslatedTablesWithSourceColumn()
    {
        const string Output = """
            Nombre     Id           Versión  Disponible Origen
            --------------------------------------------------
            Git        Git.Git      2.55     2.56       winget
            1 actualizaciones disponibles.

            Otros paquetes:
            Nombre     Id           Versión  Disponible Origen
            --------------------------------------------------
            Deno       DenoLand.Deno 2.9     2.10       winget
            """;

        Assert.Equal(["Git.Git", "DenoLand.Deno"], WingetParser.Parse(Output).Select(package => package.Id));
    }

    [Theory]
    [InlineData("Some long na… Vendor.App 1.0 2.0")]
    [InlineData("App Vendor.A… 1.0 2.0")]
    [InlineData("App -Vendor.App 1.0 2.0")]
    [InlineData("App Vendor.App;calc 1.0 2.0")]
    [InlineData("App 1.2 beta 2.0")]
    [InlineData("No installed package found matching input criteria.")]
    public void Parser_SkipsRowsItDoesNotFullyUnderstand(string row) =>
        Assert.Empty(WingetParser.Parse($"{new string('-', 60)}\n{row}\n"));

    [Fact]
    public async Task Scan_ListsUpgrades()
    {
        Assert.Null(_winget.GetState().ScannedAtUtc);

        Assert.Equal(WingetPhase.Scanning, _winget.StartScan().Phase);
        await _winget.Work;

        var state = _winget.GetState();
        Assert.Equal(WingetPhase.Idle, state.Phase);
        Assert.Null(state.ScanErrorCode);
        Assert.Equal(3, state.Items.Count);
    }

    [Fact]
    public async Task Upgrade_RunsOnlySelectedPackagesWithFixedArguments()
    {
        await ScanAsync();

        _winget.StartUpgrade(["REALiX.HWiNFO"], confirmedAll: false);
        await _winget.Work;

        var call = Assert.Single(_runner.Calls);
        Assert.Equal(
            [
                "upgrade", "--id", "REALiX.HWiNFO", "--exact", "--source", "winget", "--silent",
                "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity",
            ],
            call);
        Assert.Equal(WingetItemStatus.Done, StatusOf("REALiX.HWiNFO"));
        Assert.Equal(WingetItemStatus.Available, StatusOf("7zip.7zip"));
    }

    [Theory]
    [InlineData("Other.Package")]
    [InlineData("--all")]
    [InlineData("7ZIP.7ZIP")]
    public async Task Upgrade_RejectsIdsOutsideTheList(string id)
    {
        await ScanAsync();

        var error = Assert.Throws<WingetException>(() => _winget.StartUpgrade(["7zip.7zip", id], false));

        Assert.Equal("winget_selection_invalid", error.ErrorCode);
        Assert.Empty(_runner.Calls);
    }

    [Fact]
    public async Task UpgradingEverything_NeedsSecondConfirmation()
    {
        await ScanAsync();
        string[] all = ["7zip.7zip", "REALiX.HWiNFO", "Ubisoft.Connect"];

        var error = Assert.Throws<WingetException>(() => _winget.StartUpgrade(all, confirmedAll: false));
        Assert.Equal("confirm_all_required", error.ErrorCode);
        Assert.Empty(_runner.Calls);

        _winget.StartUpgrade(all, confirmedAll: true);
        await _winget.Work;
        Assert.Equal(3, _runner.Calls.Count);
        Assert.All(_winget.GetState().Items, item => Assert.Equal(WingetItemStatus.Done, item.Status));
    }

    [Fact]
    public async Task Cancel_SkipsQueuedPackagesButFinishesTheRunningOne()
    {
        await ScanAsync();
        _runner.Hold = true;
        _winget.StartUpgrade(["7zip.7zip", "REALiX.HWiNFO"], false);
        await WaitUntilAsync(() => StatusOf("7zip.7zip") == WingetItemStatus.Upgrading);

        Assert.Equal("winget_busy", Assert.Throws<WingetException>(() => _winget.StartScan()).ErrorCode);
        Assert.True(_winget.CancelRemaining().Cancelling);
        _runner.Release();
        await _winget.Work;

        Assert.Equal(WingetItemStatus.Done, StatusOf("7zip.7zip"));
        Assert.Equal(WingetItemStatus.Cancelled, StatusOf("REALiX.HWiNFO"));
        Assert.Single(_runner.Calls);
    }

    [Theory]
    [InlineData(0x8A15010C, WingetItemStatus.Failed, "declined_on_pc")]
    [InlineData(0x8A150101, WingetItemStatus.Failed, "app_in_use")]
    [InlineData(0x8A150109, WingetItemStatus.RestartRequired, null)]
    [InlineData(1603, WingetItemStatus.Failed, "install_failed")]
    public async Task Upgrade_ExplainsExitCodesAndContinues(uint exitCode, WingetItemStatus status, string? error)
    {
        await ScanAsync();
        _runner.ExitCodes["7zip.7zip"] = unchecked((int)exitCode);

        _winget.StartUpgrade(["7zip.7zip", "REALiX.HWiNFO"], false);
        await _winget.Work;

        var item = _winget.GetState().Items.Single(item => item.Package.Id == "7zip.7zip");
        Assert.Equal((status, error), (item.Status, item.ErrorCode));
        Assert.Equal(WingetItemStatus.Done, StatusOf("REALiX.HWiNFO"));
    }

    [Theory]
    [InlineData(ObsActivity.Idle, WingetItemStatus.Failed)]
    [InlineData(ObsActivity.Unverified, WingetItemStatus.Failed)]
    [InlineData(ObsActivity.NotRunning, WingetItemStatus.Done)]
    public async Task Obs_IsOnlyUpgradedWhileClosed(ObsActivity activity, WingetItemStatus expected)
    {
        _runner.ListOutput = $"{new string('-', 60)}\nOBS Studio OBSProject.OBSStudio 33.0 33.1\n";
        _obs = activity;
        await ScanAsync();

        _winget.StartUpgrade(["OBSProject.OBSStudio"], false);
        await _winget.Work;

        Assert.Equal(expected, StatusOf("OBSProject.OBSStudio"));
        Assert.Equal(expected == WingetItemStatus.Done ? 1 : 0, _runner.Calls.Count);
    }

    private async Task ScanAsync()
    {
        _winget.StartScan();
        await _winget.Work;
        _runner.Calls.Clear();
    }

    private WingetItemStatus StatusOf(string id) =>
        _winget.GetState().Items.Single(item => item.Package.Id == id).Status;

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }
}
