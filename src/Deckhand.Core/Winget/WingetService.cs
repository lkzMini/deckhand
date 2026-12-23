using Deckhand.Core.Obs;

namespace Deckhand.Core.Winget;

public sealed record WingetRunResult(int ExitCode, string Output);

/// <summary>Runs winget.exe with a fixed argument list, without a shell. Tests use a fake.</summary>
public interface IWingetRunner
{
    /// <summary>Must never kill a running winget: that could leave a half-installed program.</summary>
    Task<WingetRunResult> RunAsync(IReadOnlyList<string> arguments);
}

public enum WingetPhase
{
    Idle,
    Scanning,
    Upgrading,
}

public enum WingetItemStatus
{
    Available,
    Queued,
    Upgrading,
    Done,
    RestartRequired,
    Failed,
    Cancelled,
}

public sealed record WingetItem(WingetPackage Package, WingetItemStatus Status, string? ErrorCode = null);

/// <summary><see cref="ScannedAtUtc"/> is null until the first scan of this session.</summary>
public sealed record WingetState(
    WingetPhase Phase,
    DateTimeOffset? ScannedAtUtc,
    string? ScanErrorCode,
    bool Cancelling,
    IReadOnlyList<WingetItem> Items);

/// <summary>Sanitized failure that is safe to return to an API client.</summary>
public sealed class WingetException(string errorCode, string message) : Exception(message)
{
    public string ErrorCode { get; } = errorCode;
}

/// <summary>
/// Lists pending upgrades and applies the ones the user picked, one after another. Only ids from the
/// last scan are accepted. Installers ask for elevation themselves through UAC on the PC.
/// </summary>
public sealed class WingetService
{
    private const string ObsPackageId = "OBSProject.OBSStudio";

    private readonly object _gate = new();
    private readonly IWingetRunner _runner;
    private readonly Func<CancellationToken, Task<ObsActivity>> _getObsActivity;
    private readonly TimeProvider _timeProvider;
    private readonly List<WingetItem> _items = [];
    private WingetPhase _phase = WingetPhase.Idle;
    private DateTimeOffset? _scannedAt;
    private string? _scanError;
    private bool _cancelling;

    public WingetService(
        IWingetRunner runner,
        Func<CancellationToken, Task<ObsActivity>> getObsActivity,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(getObsActivity);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _runner = runner;
        _getObsActivity = getObsActivity;
        _timeProvider = timeProvider;
    }

    /// <summary>The scan or upgrade in progress, for tests.</summary>
    internal Task Work { get; private set; } = Task.CompletedTask;

    public WingetState GetState()
    {
        lock (_gate)
        {
            return new WingetState(_phase, _scannedAt, _scanError, _cancelling, _items.ToList());
        }
    }

    public WingetState StartScan()
    {
        lock (_gate)
        {
            // Asking twice for the same scan is harmless.
            if (_phase == WingetPhase.Scanning)
            {
                return GetState();
            }

            ThrowIfBusy();
            _phase = WingetPhase.Scanning;
            _scanError = null;
            _items.Clear();
            Work = Task.Run(ScanAsync);
            return GetState();
        }
    }

    /// <param name="ids">Ids from the last scan.</param>
    /// <param name="confirmedAll">The user confirmed a second time that everything is upgraded.</param>
    public WingetState StartUpgrade(IReadOnlyList<string> ids, bool confirmedAll)
    {
        ArgumentNullException.ThrowIfNull(ids);
        lock (_gate)
        {
            ThrowIfBusy();
            var selected = new HashSet<string>(ids, StringComparer.Ordinal);
            var available = _items
                .Where(item => item.Status is not (WingetItemStatus.Done or WingetItemStatus.RestartRequired))
                .Select(item => item.Package.Id)
                .ToHashSet(StringComparer.Ordinal);
            if (selected.Count == 0 || !selected.IsSubsetOf(available))
            {
                throw new WingetException(
                    "winget_selection_invalid",
                    "The selection does not match the current list of upgrades.");
            }

            if (selected.Count == available.Count && selected.Count > 1 && !confirmedAll)
            {
                throw new WingetException(
                    "confirm_all_required",
                    "Upgrading everything must be confirmed a second time.");
            }

            for (var index = 0; index < _items.Count; index++)
            {
                if (selected.Contains(_items[index].Package.Id))
                {
                    _items[index] = new WingetItem(_items[index].Package, WingetItemStatus.Queued);
                }
            }

            _phase = WingetPhase.Upgrading;
            _cancelling = false;
            Work = Task.Run(UpgradeAsync);
            return GetState();
        }
    }

    /// <summary>Skips the upgrades that have not started. The running one always finishes.</summary>
    public WingetState CancelRemaining()
    {
        lock (_gate)
        {
            if (_phase == WingetPhase.Upgrading)
            {
                _cancelling = true;
                for (var index = 0; index < _items.Count; index++)
                {
                    if (_items[index].Status == WingetItemStatus.Queued)
                    {
                        _items[index] = _items[index] with { Status = WingetItemStatus.Cancelled };
                    }
                }
            }

            return GetState();
        }
    }

    internal static IReadOnlyList<string> UpgradeArguments(string id) =>
    [
        "upgrade", "--id", id, "--exact", "--source", "winget", "--silent",
        "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity",
    ];

    private async Task ScanAsync()
    {
        IReadOnlyList<WingetPackage> packages = [];
        string? error = null;
        try
        {
            var result = await _runner.RunAsync(
                ["upgrade", "--source", "winget", "--accept-source-agreements", "--disable-interactivity"])
                .ConfigureAwait(false);
            packages = WingetParser.Parse(result.Output);
            if (packages.Count == 0 && !WingetExitCode.MeansNothingToDo(result.ExitCode))
            {
                error = "winget_failed";
            }
        }
        catch (Exception)
        {
            error = "winget_unavailable";
        }

        lock (_gate)
        {
            _items.AddRange(packages.Select(package => new WingetItem(package, WingetItemStatus.Available)));
            _scanError = error;
            _scannedAt = _timeProvider.GetUtcNow();
            _phase = WingetPhase.Idle;
        }
    }

    private async Task UpgradeAsync()
    {
        while (TakeNext() is { } id)
        {
            var (status, error) = await UpgradeOneAsync(id).ConfigureAwait(false);
            lock (_gate)
            {
                var index = _items.FindIndex(item => item.Package.Id == id);
                _items[index] = _items[index] with { Status = status, ErrorCode = error };
            }
        }
    }

    private string? TakeNext()
    {
        lock (_gate)
        {
            var index = _items.FindIndex(item => item.Status == WingetItemStatus.Queued);
            if (index < 0)
            {
                _phase = WingetPhase.Idle;
                _cancelling = false;
                return null;
            }

            _items[index] = _items[index] with { Status = WingetItemStatus.Upgrading };
            return _items[index].Package.Id;
        }
    }

    private async Task<(WingetItemStatus Status, string? ErrorCode)> UpgradeOneAsync(string id)
    {
        try
        {
            // The OBS installer closes OBS, so the same rule applies as for closing it.
            if (string.Equals(id, ObsPackageId, StringComparison.OrdinalIgnoreCase))
            {
                var activity = await _getObsActivity(CancellationToken.None).ConfigureAwait(false);
                if (activity != ObsActivity.NotRunning)
                {
                    return (WingetItemStatus.Failed, "obs_running");
                }
            }

            var result = await _runner.RunAsync(UpgradeArguments(id)).ConfigureAwait(false);
            return WingetExitCode.Interpret(result.ExitCode);
        }
        catch (Exception)
        {
            return (WingetItemStatus.Failed, "winget_unavailable");
        }
    }

    private void ThrowIfBusy()
    {
        if (_phase != WingetPhase.Idle)
        {
            throw new WingetException("winget_busy", "winget is already working.");
        }
    }
}

/// <summary>Documented winget return codes that deserve their own explanation.</summary>
internal static class WingetExitCode
{
    private const uint NoApplicationsFound = 0x8A150014;
    private const uint UpdateNotApplicable = 0x8A15002B;

    public static bool MeansNothingToDo(int exitCode) =>
        exitCode == 0 || (uint)exitCode is NoApplicationsFound or UpdateNotApplicable;

    public static (WingetItemStatus Status, string? ErrorCode) Interpret(int exitCode) => (uint)exitCode switch
    {
        0 => (WingetItemStatus.Done, null),
        0x8A150109 or 0x8A15010B => (WingetItemStatus.RestartRequired, null),
        0x8A15010A => (WingetItemStatus.Failed, "restart_first"),
        0x8A150101 or 0x8A150103 or 0x8A150111 => (WingetItemStatus.Failed, "app_in_use"),
        0x8A150102 => (WingetItemStatus.Failed, "installer_busy"),
        0x8A150105 => (WingetItemStatus.Failed, "disk_full"),
        0x8A15010C or 0x800704C7 => (WingetItemStatus.Failed, "declined_on_pc"),
        0x8A150008 => (WingetItemStatus.Failed, "download_failed"),
        0x8A150011 => (WingetItemStatus.Failed, "hash_mismatch"),
        UpdateNotApplicable or NoApplicationsFound => (WingetItemStatus.Failed, "not_applicable"),
        _ => (WingetItemStatus.Failed, "install_failed"),
    };
}
