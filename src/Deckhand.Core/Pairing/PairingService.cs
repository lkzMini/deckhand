using System.Security.Cryptography;
using System.Text;
using Deckhand.Core.Devices;

namespace Deckhand.Core.Pairing;

public enum PairingCodeState
{
    None,
    Active,
    Expired,
    Invalidated,
    Consumed,
}

public enum PairingFailure
{
    None,
    InvalidDeviceName,
    NoActiveCode,
    InvalidCode,
    CodeExpired,
    CodeInvalidated,
}

public sealed record PairingCodeSnapshot(
    PairingCodeState State,
    string? DisplayCode,
    DateTimeOffset? ExpiresAtUtc,
    int FailedAttempts,
    int MaxFailedAttempts,
    int RemainingAttempts);

public sealed record PairingOutcome(bool Success, string? Token, DeviceInfo? Device, PairingFailure Failure);

/// <summary>
/// Manages the single active one-time pairing code. Codes are short-lived, single-use,
/// and invalidated after <see cref="MaxFailedAttempts"/> failed attempts.
/// </summary>
public sealed class PairingService
{
    public const int MaxFailedAttempts = 5;
    public const int CodeLength = 8;
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(2);

    // 32 unambiguous characters (no I, O, 0 or 1), exactly 5 bits per character.
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    private readonly object _gate = new();
    private readonly DeviceStore _devices;
    private readonly TimeProvider _timeProvider;

    private string? _activeCode;
    private DateTimeOffset? _expiresAtUtc;
    private int _failedAttempts;
    private PairingCodeState _state = PairingCodeState.None;

    public PairingService(DeviceStore devices, TimeProvider timeProvider)
    {
        _devices = devices ?? throw new ArgumentNullException(nameof(devices));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    /// <summary>
    /// Generates a fresh code, replacing any previous code and resetting failed attempts.
    /// </summary>
    public PairingCodeSnapshot GenerateCode()
    {
        Span<byte> randomBytes = stackalloc byte[CodeLength];
        RandomNumberGenerator.Fill(randomBytes);

        var characters = new char[CodeLength];
        for (var i = 0; i < CodeLength; i++)
        {
            characters[i] = Alphabet[randomBytes[i] & 31];
        }

        lock (_gate)
        {
            _activeCode = new string(characters);
            _expiresAtUtc = _timeProvider.GetUtcNow() + CodeLifetime;
            _failedAttempts = 0;
            _state = PairingCodeState.Active;
            return SnapshotLocked();
        }
    }

    public PairingCodeSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            ExpireIfNeeded();
            return SnapshotLocked();
        }
    }

    /// <summary>
    /// Removes the active code, for example when the tray pairing dialog is closed.
    /// </summary>
    public void ClearCode()
    {
        lock (_gate)
        {
            _activeCode = null;
            _expiresAtUtc = null;
            _failedAttempts = 0;
            _state = PairingCodeState.None;
        }
    }

    /// <summary>
    /// Attempts to exchange a pairing code for a per-device token.
    /// </summary>
    public PairingOutcome Pair(string? code, string? deviceName)
    {
        lock (_gate)
        {
            ExpireIfNeeded();

            var normalizedName = NormalizeDeviceName(deviceName);
            if (normalizedName is null)
            {
                return new PairingOutcome(false, null, null, PairingFailure.InvalidDeviceName);
            }

            if (_state != PairingCodeState.Active || _activeCode is null)
            {
                var failure = _state switch
                {
                    PairingCodeState.Expired => PairingFailure.CodeExpired,
                    PairingCodeState.Invalidated => PairingFailure.CodeInvalidated,
                    _ => PairingFailure.NoActiveCode,
                };
                return new PairingOutcome(false, null, null, failure);
            }

            var normalizedCode = NormalizeCode(code);
            var matches = normalizedCode is not null && FixedTimeCodeEquals(normalizedCode, _activeCode);
            if (!matches)
            {
                _failedAttempts++;
                if (_failedAttempts >= MaxFailedAttempts)
                {
                    _activeCode = null;
                    _expiresAtUtc = null;
                    _state = PairingCodeState.Invalidated;
                    return new PairingOutcome(false, null, null, PairingFailure.CodeInvalidated);
                }

                return new PairingOutcome(false, null, null, PairingFailure.InvalidCode);
            }

            // Only consume the code once the device has been persisted successfully.
            var registration = _devices.AddDevice(normalizedName);
            _activeCode = null;
            _expiresAtUtc = null;
            _failedAttempts = 0;
            _state = PairingCodeState.Consumed;

            return new PairingOutcome(true, registration.Token, registration.Device, PairingFailure.None);
        }
    }

    private void ExpireIfNeeded()
    {
        if (_state == PairingCodeState.Active
            && _expiresAtUtc is { } expiresAt
            && _timeProvider.GetUtcNow() >= expiresAt)
        {
            _activeCode = null;
            _expiresAtUtc = null;
            _state = PairingCodeState.Expired;
        }
    }

    private PairingCodeSnapshot SnapshotLocked()
    {
        var isActive = _state == PairingCodeState.Active;
        return new PairingCodeSnapshot(
            _state,
            isActive && _activeCode is not null ? FormatCode(_activeCode) : null,
            isActive ? _expiresAtUtc : null,
            _failedAttempts,
            MaxFailedAttempts,
            Math.Max(0, MaxFailedAttempts - _failedAttempts));
    }

    private static string FormatCode(string normalizedCode) =>
        $"{normalizedCode[..4]}-{normalizedCode[4..]}";

    private static string? NormalizeCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return null;
        }

        var builder = new StringBuilder(CodeLength);
        foreach (var character in code)
        {
            if (character == '-' || char.IsWhiteSpace(character))
            {
                continue;
            }

            if (builder.Length >= CodeLength)
            {
                return null;
            }

            builder.Append(char.ToUpperInvariant(character));
        }

        return builder.Length == CodeLength ? builder.ToString() : null;
    }

    private static bool FixedTimeCodeEquals(string candidate, string expected)
    {
        var candidateHash = SHA256.HashData(Encoding.UTF8.GetBytes(candidate));
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        return CryptographicOperations.FixedTimeEquals(candidateHash, expectedHash);
    }

    private static string? NormalizeDeviceName(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            return null;
        }

        var trimmed = deviceName.Trim();
        if (trimmed.Length > 64)
        {
            return null;
        }

        return trimmed.Any(char.IsControl) ? null : trimmed;
    }
}
