using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Deckhand.Core.Certificates;

/// <summary>
/// Helpers for the SHA-256 certificate fingerprint shown in the tray and pinned by clients.
/// </summary>
public static class Fingerprint
{
    public static string ComputeSha256Hex(X509Certificate2 certificate)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        return Convert.ToHexString(SHA256.HashData(certificate.RawData));
    }

    /// <summary>
    /// Formats an even-length hex string as colon-separated bytes, for example AA:BB:CC.
    /// </summary>
    public static string FormatColon(string hex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hex);
        if (hex.Length % 2 != 0)
        {
            throw new ArgumentException("Hex input must have an even number of characters.", nameof(hex));
        }

        return string.Join(':', Enumerable.Range(0, hex.Length / 2).Select(i => hex.Substring(i * 2, 2)));
    }

    /// <summary>
    /// Formats a fingerprint over multiple lines to make visual comparison easier.
    /// </summary>
    public static string FormatMultiline(string hex, int bytesPerLine = 16)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bytesPerLine, 1);

        var charsPerLine = bytesPerLine * 2;
        var lines = new List<string>();
        for (var offset = 0; offset < hex.Length; offset += charsPerLine)
        {
            var length = Math.Min(charsPerLine, hex.Length - offset);
            lines.Add(FormatColon(hex.Substring(offset, length)));
        }

        return string.Join(Environment.NewLine, lines);
    }
}
