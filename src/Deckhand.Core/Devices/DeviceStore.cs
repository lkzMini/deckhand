using System.Security.Cryptography;
using System.Text.Json;
using Deckhand.Core.Security;

namespace Deckhand.Core.Devices;

/// <summary>
/// Public information about a paired device. Tokens and token hashes are never exposed here.
/// </summary>
public sealed record DeviceInfo(string Id, string Name, DateTimeOffset CreatedAtUtc, DateTimeOffset? LastUsedAtUtc);

public sealed record DevicePairingResult(string Token, DeviceInfo Device);

/// <summary>
/// Stores paired devices and authorizes bearer tokens. Only SHA-256 token hashes are persisted.
/// </summary>
public sealed class DeviceStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private static readonly TimeSpan LastUsedPersistInterval = TimeSpan.FromMinutes(1);

    private readonly object _gate = new();
    private readonly string _filePath;
    private readonly TimeProvider _timeProvider;
    private List<DeviceEntry> _entries;

    public DeviceStore(string filePath, TimeProvider timeProvider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = Path.GetFullPath(filePath);
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _entries = Load();
    }

    public string FilePath => _filePath;

    public int DeviceCount
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>
    /// Creates a new device with a fresh random token. The plaintext token is returned once.
    /// </summary>
    public DevicePairingResult AddDevice(string deviceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceName);

        var token = TokenGenerator.CreateToken();
        var entry = new DeviceEntry
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = deviceName,
            TokenHash = TokenGenerator.HashToken(token),
            CreatedAtUtc = _timeProvider.GetUtcNow(),
            LastUsedAtUtc = null,
        };

        lock (_gate)
        {
            var next = new List<DeviceEntry>(_entries) { entry };
            Save(next);
            _entries = next;
        }

        return new DevicePairingResult(token, entry.ToInfo());
    }

    /// <summary>
    /// Returns the matching device for a valid bearer token, or null.
    /// </summary>
    public DeviceInfo? Authenticate(string token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return null;
        }

        var tokenHash = TokenGenerator.HashTokenBytes(token);
        DeviceEntry? match = null;

        lock (_gate)
        {
            foreach (var entry in _entries)
            {
                var storedHash = Convert.FromBase64String(entry.TokenHash);
                if (CryptographicOperations.FixedTimeEquals(storedHash, tokenHash))
                {
                    match = entry;
                }
            }

            if (match is null)
            {
                return null;
            }

            var now = _timeProvider.GetUtcNow();
            if (match.LastUsedAtUtc is null || now - match.LastUsedAtUtc.Value >= LastUsedPersistInterval)
            {
                var updated = match with { LastUsedAtUtc = now };
                var next = _entries
                    .Select(entry => ReferenceEquals(entry, match) ? updated : entry)
                    .ToList();

                // Last-used is informational; do not fail an otherwise valid request if it cannot be saved.
                try
                {
                    Save(next);
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }

                _entries = next;
                match = updated;
            }

            return match.ToInfo();
        }
    }

    public IReadOnlyList<DeviceInfo> ListDevices()
    {
        lock (_gate)
        {
            return _entries.Select(entry => entry.ToInfo()).ToList();
        }
    }

    public bool Revoke(string deviceId)
    {
        ArgumentException.ThrowIfNullOrEmpty(deviceId);

        lock (_gate)
        {
            var next = _entries.Where(entry => !string.Equals(entry.Id, deviceId, StringComparison.Ordinal)).ToList();
            if (next.Count == _entries.Count)
            {
                return false;
            }

            Save(next);
            _entries = next;
            return true;
        }
    }

    private List<DeviceEntry> Load()
    {
        if (!File.Exists(_filePath))
        {
            return [];
        }

        DevicesDocument? document;
        try
        {
            var json = File.ReadAllText(_filePath);
            document = JsonSerializer.Deserialize<DevicesDocument>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The devices file '{_filePath}' is not valid JSON.", ex);
        }

        if (document is null)
        {
            throw new InvalidDataException($"The devices file '{_filePath}' is empty or invalid.");
        }

        if (document.Version != DevicesDocument.CurrentVersion)
        {
            throw new InvalidDataException(
                $"The devices file '{_filePath}' has unsupported version {document.Version}.");
        }

        if (document.Devices is null)
        {
            throw new InvalidDataException($"The devices file '{_filePath}' has no devices list.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        var entries = new List<DeviceEntry>(document.Devices.Count);

        foreach (var entry in document.Devices)
        {
            if (entry is null
                || string.IsNullOrWhiteSpace(entry.Id)
                || string.IsNullOrWhiteSpace(entry.Name)
                || string.IsNullOrWhiteSpace(entry.TokenHash))
            {
                throw new InvalidDataException($"The devices file '{_filePath}' contains an incomplete device entry.");
            }

            byte[] hash;
            try
            {
                hash = Convert.FromBase64String(entry.TokenHash);
            }
            catch (FormatException ex)
            {
                throw new InvalidDataException($"The devices file '{_filePath}' contains an invalid token hash.", ex);
            }

            if (hash.Length != TokenGenerator.TokenHashSizeBytes)
            {
                throw new InvalidDataException($"The devices file '{_filePath}' contains an invalid token hash length.");
            }

            if (!ids.Add(entry.Id) || !hashes.Add(entry.TokenHash))
            {
                throw new InvalidDataException($"The devices file '{_filePath}' contains duplicate device entries.");
            }

            entries.Add(new DeviceEntry
            {
                Id = entry.Id,
                Name = entry.Name,
                TokenHash = entry.TokenHash,
                CreatedAtUtc = entry.CreatedAtUtc,
                LastUsedAtUtc = entry.LastUsedAtUtc,
            });
        }

        return entries;
    }

    private void Save(IReadOnlyList<DeviceEntry> entries)
    {
        var documentEntries = new List<DeviceEntry?>(entries.Count);
        foreach (var entry in entries)
        {
            documentEntries.Add(new DeviceEntry
            {
                Id = entry.Id,
                Name = entry.Name,
                TokenHash = entry.TokenHash,
                CreatedAtUtc = entry.CreatedAtUtc,
                LastUsedAtUtc = entry.LastUsedAtUtc,
            });
        }

        var document = new DevicesDocument
        {
            Version = DevicesDocument.CurrentVersion,
            Devices = documentEntries,
        };

        var json = JsonSerializer.Serialize(document, JsonOptions);
        Configuration.AtomicFile.WriteAllText(_filePath, json);
    }

    private sealed record DeviceEntry
    {
        public required string Id { get; init; }
        public required string Name { get; init; }
        public required string TokenHash { get; init; }
        public required DateTimeOffset CreatedAtUtc { get; init; }
        public DateTimeOffset? LastUsedAtUtc { get; init; }

        public DeviceInfo ToInfo() => new(Id, Name, CreatedAtUtc, LastUsedAtUtc);
    }

    private sealed class DevicesDocument
    {
        public const int CurrentVersion = 1;

        public int Version { get; set; } = CurrentVersion;
        public List<DeviceEntry?>? Devices { get; set; } = [];
    }
}
