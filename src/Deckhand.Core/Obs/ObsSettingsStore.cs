using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Deckhand.Core.Configuration;

namespace Deckhand.Core.Obs;

/// <summary>Protects a secret for the current Windows user (DPAPI in the agent, a fake in tests).</summary>
public interface ISecretProtector
{
    byte[] Protect(byte[] plaintext);

    byte[] Unprotect(byte[] protectedData);
}

/// <summary>
/// Stores the obs-websocket password in obs.json, protected for the current Windows user. The
/// password never leaves the PC: it is not logged and no API response contains it.
/// </summary>
public sealed class ObsSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly object _gate = new();
    private readonly string _path;
    private readonly ISecretProtector _protector;
    private long _version;

    public ObsSettingsStore(string path, ISecretProtector protector)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(protector);
        _path = Path.GetFullPath(path);
        _protector = protector;
    }

    /// <summary>Changes every time the password is saved or removed.</summary>
    public long Version => Interlocked.Read(ref _version);

    public bool HasPassword => GetPassword() is not null;

    /// <summary>Returns the password, or null when it is missing or cannot be decrypted by this user.</summary>
    public string? GetPassword()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_path))
                {
                    return null;
                }

                var file = JsonSerializer.Deserialize<ObsFile>(File.ReadAllText(_path), JsonOptions);
                if (string.IsNullOrEmpty(file?.ProtectedPassword))
                {
                    return null;
                }

                var plaintext = _protector.Unprotect(Convert.FromBase64String(file.ProtectedPassword));
                return plaintext.Length == 0 ? null : Encoding.UTF8.GetString(plaintext);
            }
            catch (Exception ex) when (ex is JsonException or FormatException or CryptographicException
                or IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    public void SetPassword(string password)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        lock (_gate)
        {
            var file = new ObsFile(Convert.ToBase64String(_protector.Protect(Encoding.UTF8.GetBytes(password))));
            AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(file, JsonOptions));
            Interlocked.Increment(ref _version);
        }
    }

    public void ClearPassword()
    {
        lock (_gate)
        {
            File.Delete(_path);
            Interlocked.Increment(ref _version);
        }
    }

    private sealed record ObsFile(string? ProtectedPassword);
}
