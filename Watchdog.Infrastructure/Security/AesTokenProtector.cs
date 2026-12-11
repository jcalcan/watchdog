using System.Security.Cryptography;
using System.Text;
using Watchdog.Core.Security;

namespace Watchdog.Infrastructure.Security;

/// <summary>
/// AES-256-GCM token protector. The 256-bit key is supplied at construction from
/// the TOKEN_ENCRYPTION_KEY environment variable (resolved in DI); there is no
/// hardcoded fallback. Ciphertext layout is nonce(12) || tag(16) || ciphertext,
/// Base64-encoded. GCM provides authenticated encryption, so tampering is
/// detected on decrypt. Plaintext is never logged.
/// </summary>
public sealed class AesTokenProtector : ITokenProtector
{
    private const int NonceSize = 12; // AES-GCM standard nonce size (96 bits)
    private const int TagSize = 16;   // AES-GCM authentication tag (128 bits)

    private readonly byte[] _key;

    public AesTokenProtector(byte[] key)
    {
        if (key is null || key.Length != 32)
        {
            throw new ArgumentException(
                "TOKEN_ENCRYPTION_KEY must decode to exactly 32 bytes (AES-256).", nameof(key));
        }
        _key = key;
    }

    /// <summary>
    /// Builds a protector from the raw TOKEN_ENCRYPTION_KEY string. The key may be
    /// Base64 (preferred) or hex; it must decode to 32 bytes. Throws if absent or
    /// the wrong length so the app fails fast at startup rather than running with
    /// a weak/implicit key.
    /// </summary>
    public static AesTokenProtector FromConfiguredKey(string? configuredKey)
    {
        if (string.IsNullOrWhiteSpace(configuredKey))
        {
            throw new InvalidOperationException(
                "TOKEN_ENCRYPTION_KEY is not set. A 32-byte Base64 (or 64-char hex) key is required to encrypt Ring tokens at rest.");
        }

        var key = DecodeKey(configuredKey.Trim());
        return new AesTokenProtector(key);
    }

    public string Protect(string plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);

        var plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var ciphertext = new byte[plaintextBytes.Length];
        var tag = new byte[TagSize];

        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, plaintextBytes, ciphertext, tag);

        var output = new byte[NonceSize + TagSize + ciphertext.Length];
        Buffer.BlockCopy(nonce, 0, output, 0, NonceSize);
        Buffer.BlockCopy(tag, 0, output, NonceSize, TagSize);
        Buffer.BlockCopy(ciphertext, 0, output, NonceSize + TagSize, ciphertext.Length);
        return Convert.ToBase64String(output);
    }

    public string Unprotect(string ciphertext)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);

        var input = Convert.FromBase64String(ciphertext);
        if (input.Length < NonceSize + TagSize)
        {
            throw new CryptographicException("Ciphertext is too short to be valid.");
        }

        var nonce = new byte[NonceSize];
        var tag = new byte[TagSize];
        var payload = new byte[input.Length - NonceSize - TagSize];
        Buffer.BlockCopy(input, 0, nonce, 0, NonceSize);
        Buffer.BlockCopy(input, NonceSize, tag, 0, TagSize);
        Buffer.BlockCopy(input, NonceSize + TagSize, payload, 0, payload.Length);

        var plaintext = new byte[payload.Length];
        using var aes = new AesGcm(_key, TagSize);
        aes.Decrypt(nonce, payload, tag, plaintext);
        return Encoding.UTF8.GetString(plaintext);
    }

    private static byte[] DecodeKey(string configuredKey)
    {
        // Try Base64 first, then hex.
        try
        {
            var bytes = Convert.FromBase64String(configuredKey);
            if (bytes.Length == 32)
            {
                return bytes;
            }
        }
        catch (FormatException)
        {
            // fall through to hex
        }

        if (configuredKey.Length == 64 && IsHex(configuredKey))
        {
            return Convert.FromHexString(configuredKey);
        }

        throw new InvalidOperationException(
            "TOKEN_ENCRYPTION_KEY must be a 32-byte key encoded as Base64 or 64 hex characters.");
    }

    private static bool IsHex(string value)
    {
        foreach (var c in value)
        {
            var isHexDigit = c is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F';
            if (!isHexDigit)
            {
                return false;
            }
        }
        return true;
    }
}
