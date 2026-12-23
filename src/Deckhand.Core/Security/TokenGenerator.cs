using System.Security.Cryptography;
using System.Text;

namespace Deckhand.Core.Security;

/// <summary>
/// Creates high-entropy device tokens and hashes them for storage and lookup.
/// </summary>
public static class TokenGenerator
{
    public const int TokenSizeBytes = 32;
    public const int TokenHashSizeBytes = 32;

    /// <summary>
    /// Returns a 256-bit random token encoded as base64url (43 characters, no padding).
    /// </summary>
    public static string CreateToken()
    {
        Span<byte> bytes = stackalloc byte[TokenSizeBytes];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static string HashToken(string token)
    {
        ArgumentException.ThrowIfNullOrEmpty(token);
        return Convert.ToBase64String(HashTokenBytes(token));
    }

    public static byte[] HashTokenBytes(string token)
    {
        ArgumentException.ThrowIfNullOrEmpty(token);
        return SHA256.HashData(Encoding.UTF8.GetBytes(token));
    }
}
