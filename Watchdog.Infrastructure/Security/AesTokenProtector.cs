using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Watchdog.Core.Security;

namespace Watchdog.Infrastructure.Security;

/// <summary>
/// AES-256-GCM authenticated token protector with key versioning for rotation.
///
/// Encryption always uses the single ACTIVE key (the newest). Each ciphertext
/// embeds the id of the key that produced it, so after rotating in a new active
/// key the protector can still decrypt tokens written under older keys. GCM
/// provides authenticated encryption: any change to the version, key id, nonce,
/// tag, or ciphertext fails the authentication check on decrypt.
///
/// On-the-wire layout (then Base64):
///   version(1) | keyId(4, big-endian) | nonce(12) | tag(16) | ciphertext(n)
///
/// The version byte distinguishes this format (v2, versioned) from any future
/// change. Keys and their ids come from configuration (TOKEN_ENCRYPTION_KEY and,
/// optionally, older keys for rotation); there is no hardcoded key. Plaintext is
/// never logged.
/// </summary>
public sealed class AesTokenProtector : ITokenProtector
{
    private const byte FormatVersion = 2; // v2 = versioned, keyed AES-GCM
    private const int VersionSize = 1;
    private const int KeyIdSize = 4;
    private const int NonceSize = 12; // AES-GCM standard nonce (96 bits)
    private const int TagSize = 16;   // AES-GCM tag (128 bits)
    private const int HeaderSize = VersionSize + KeyIdSize + NonceSize + TagSize;

    private readonly IReadOnlyDictionary<int, byte[]> _keys;
    private readonly int _activeKeyId;

    /// <summary>
    /// Builds a protector from a set of versioned keys and the id of the active
    /// key used for new encryptions. Every key must be 32 bytes (AES-256).
    /// </summary>
    public AesTokenProtector(IReadOnlyDictionary<int, byte[]> keys, int activeKeyId)
    {
        if (keys is null || keys.Count == 0)
        {
            throw new ArgumentException("At least one key is required.", nameof(keys));
        }
        foreach (var (id, key) in keys)
        {
            if (key is null || key.Length != 32)
            {
                throw new ArgumentException($"Key {id} must be exactly 32 bytes (AES-256).", nameof(keys));
            }
        }
        if (!keys.ContainsKey(activeKeyId))
        {
            throw new ArgumentException("Active key id is not present in the key set.", nameof(activeKeyId));
        }
        _keys = keys;
        _activeKeyId = activeKeyId;
    }

    /// <summary>
    /// Convenience for a single-key setup (the common case): key id 1.
    /// </summary>
    public AesTokenProtector(byte[] key)
        : this(new Dictionary<int, byte[]> { [1] = key }, 1)
    {
    }

    /// <summary>
    /// Builds a protector from the raw TOKEN_ENCRYPTION_KEY string (the active key,
    /// id 1). The key may be Base64 (preferred) or 64-char hex; it must decode to
    /// 32 bytes. Throws if absent or the wrong length so the app fails fast rather
    /// than running with a weak or implicit key. To add rotation keys later, use
    /// <see cref="FromConfiguredKeys"/>.
    /// </summary>
    public static AesTokenProtector FromConfiguredKey(string? configuredKey)
    {
        if (string.IsNullOrWhiteSpace(configuredKey))
        {
            throw new InvalidOperationException(
                "TOKEN_ENCRYPTION_KEY is not set. A 32-byte Base64 (or 64-char hex) key is required to encrypt Ring tokens at rest.");
        }
        return new AesTokenProtector(DecodeKey(configuredKey.Trim()));
    }

    /// <summary>
    /// Builds a protector from a map of key-id to raw key string plus the active
    /// key id. Lets a deploy keep old keys for decryption while a new active key
    /// encrypts new tokens (rotation). Every key must decode to 32 bytes.
    /// </summary>
    public static AesTokenProtector FromConfiguredKeys(
        IReadOnlyDictionary<int, string> configuredKeys, int activeKeyId)
    {
        if (configuredKeys is null || configuredKeys.Count == 0)
        {
            throw new InvalidOperationException("At least one TOKEN_ENCRYPTION_KEY is required.");
        }
        var decoded = configuredKeys.ToDictionary(kv => kv.Key, kv => DecodeKey(kv.Value.Trim()));
        return new AesTokenProtector(decoded, activeKeyId);
    }

    public string Protect(string plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);

        var key = _keys[_activeKeyId];
        var plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var ciphertext = new byte[plaintextBytes.Length];
        var tag = new byte[TagSize];

        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plaintextBytes, ciphertext, tag);

        var output = new byte[HeaderSize + ciphertext.Length];
        output[0] = FormatVersion;
        BinaryPrimitives.WriteInt32BigEndian(output.AsSpan(VersionSize, KeyIdSize), _activeKeyId);
        Buffer.BlockCopy(nonce, 0, output, VersionSize + KeyIdSize, NonceSize);
        Buffer.BlockCopy(tag, 0, output, VersionSize + KeyIdSize + NonceSize, TagSize);
        Buffer.BlockCopy(ciphertext, 0, output, HeaderSize, ciphertext.Length);
        return Convert.ToBase64String(output);
    }

    public string Unprotect(string ciphertext)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);

        var input = Convert.FromBase64String(ciphertext);
        if (input.Length < HeaderSize)
        {
            throw new CryptographicException("Ciphertext is too short to be valid.");
        }
        if (input[0] != FormatVersion)
        {
            throw new CryptographicException($"Unsupported token ciphertext version {input[0]}.");
        }

        var keyId = BinaryPrimitives.ReadInt32BigEndian(input.AsSpan(VersionSize, KeyIdSize));
        if (!_keys.TryGetValue(keyId, out var key))
        {
            // The key that produced this ciphertext is not configured (e.g. it was
            // retired). This is a configuration problem, not a decrypt success.
            throw new CryptographicException($"No key configured for key id {keyId}.");
        }

        var nonce = new byte[NonceSize];
        var tag = new byte[TagSize];
        var payload = new byte[input.Length - HeaderSize];
        Buffer.BlockCopy(input, VersionSize + KeyIdSize, nonce, 0, NonceSize);
        Buffer.BlockCopy(input, VersionSize + KeyIdSize + NonceSize, tag, 0, TagSize);
        Buffer.BlockCopy(input, HeaderSize, payload, 0, payload.Length);

        var plaintext = new byte[payload.Length];
        using var aes = new AesGcm(key, TagSize);
        // Throws AuthenticationTagMismatchException (a CryptographicException) if
        // any byte of header/nonce/tag/ciphertext was altered, or the wrong key.
        aes.Decrypt(nonce, payload, tag, plaintext);
        return Encoding.UTF8.GetString(plaintext);
    }

    private static byte[] DecodeKey(string configuredKey)
    {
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
