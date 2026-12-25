using System.Security.Cryptography;
using Watchdog.Infrastructure.Security;

namespace Watchdog.Tests.Security;

/// <summary>
/// L8 coverage for the authenticated token protector (AES-256-GCM, versioned):
/// round trip, tamper detection (ciphertext and tag), wrong key, unique nonce,
/// and key-versioned rotation.
/// </summary>
public class AesTokenProtectorTests
{
    private const string KeyA = "MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY="; // 32 bytes
    private const string KeyB = "YWJjZGVmMDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODk="; // 32 bytes, different

    [Fact]
    public void Round_trip_recovers_plaintext()
    {
        var p = AesTokenProtector.FromConfiguredKey(KeyA);
        const string plaintext = "ring-access-token-super-secret";
        var ciphertext = p.Protect(plaintext);
        Assert.NotEqual(plaintext, ciphertext);
        Assert.DoesNotContain(plaintext, ciphertext);
        Assert.Equal(plaintext, p.Unprotect(ciphertext));
    }

    [Fact]
    public void Tampered_ciphertext_body_is_rejected()
    {
        var p = AesTokenProtector.FromConfiguredKey(KeyA);
        var raw = Convert.FromBase64String(p.Protect("token-value-long-enough"));
        raw[^1] ^= 0xFF; // flip a bit in the ciphertext body
        Assert.ThrowsAny<CryptographicException>(() => p.Unprotect(Convert.ToBase64String(raw)));
    }

    [Fact]
    public void Tampered_tag_is_rejected()
    {
        var p = AesTokenProtector.FromConfiguredKey(KeyA);
        var raw = Convert.FromBase64String(p.Protect("token"));
        // Tag sits at offset 1(version)+4(keyId)+12(nonce) = 17, length 16.
        raw[17] ^= 0x01; // flip a bit inside the authentication tag
        Assert.ThrowsAny<CryptographicException>(() => p.Unprotect(Convert.ToBase64String(raw)));
    }

    [Fact]
    public void Wrong_key_is_rejected()
    {
        var writer = AesTokenProtector.FromConfiguredKey(KeyA);
        var ciphertext = writer.Protect("secret");

        // A protector that only knows key id 1 = KeyB cannot authenticate KeyA's
        // ciphertext (same key id, different bytes -> tag mismatch).
        var attacker = AesTokenProtector.FromConfiguredKey(KeyB);
        Assert.ThrowsAny<CryptographicException>(() => attacker.Unprotect(ciphertext));
    }

    [Fact]
    public void Nonce_is_unique_per_encryption()
    {
        var p = AesTokenProtector.FromConfiguredKey(KeyA);
        // Extract the 12-byte nonce (offset 5) from many encryptions of the same
        // input; all must be distinct.
        var nonces = new HashSet<string>();
        for (var i = 0; i < 200; i++)
        {
            var raw = Convert.FromBase64String(p.Protect("same-input"));
            var nonce = Convert.ToBase64String(raw.AsSpan(5, 12).ToArray());
            Assert.True(nonces.Add(nonce), "nonce repeated across encryptions");
        }
    }

    [Fact]
    public void Missing_key_fails_fast()
    {
        Assert.Throws<InvalidOperationException>(() => AesTokenProtector.FromConfiguredKey(null));
        Assert.Throws<InvalidOperationException>(() => AesTokenProtector.FromConfiguredKey("   "));
    }

    [Fact]
    public void Rotated_key_still_decrypts_old_ciphertext()
    {
        // Encrypt under key id 1 (KeyA).
        var v1 = AesTokenProtector.FromConfiguredKeys(
            new Dictionary<int, string> { [1] = KeyA }, activeKeyId: 1);
        var oldCiphertext = v1.Protect("legacy-token");

        // Rotate: active key is now id 2 (KeyB), but id 1 is retained for decrypt.
        var v2 = AesTokenProtector.FromConfiguredKeys(
            new Dictionary<int, string> { [1] = KeyA, [2] = KeyB }, activeKeyId: 2);

        // Old ciphertext still decrypts (via key id 1)...
        Assert.Equal("legacy-token", v2.Unprotect(oldCiphertext));

        // ...and new encryptions use key id 2 (first byte version=2, next 4 = keyId 2).
        var newRaw = Convert.FromBase64String(v2.Protect("new-token"));
        var keyId = (newRaw[1] << 24) | (newRaw[2] << 16) | (newRaw[3] << 8) | newRaw[4];
        Assert.Equal(2, keyId);
    }

    [Fact]
    public void Retired_key_id_cannot_be_decrypted()
    {
        var v1 = AesTokenProtector.FromConfiguredKeys(
            new Dictionary<int, string> { [1] = KeyA }, activeKeyId: 1);
        var ciphertext = v1.Protect("token");

        // A protector that only knows key id 2 cannot decrypt a key-id-1 ciphertext.
        var v2Only = AesTokenProtector.FromConfiguredKeys(
            new Dictionary<int, string> { [2] = KeyB }, activeKeyId: 2);
        Assert.ThrowsAny<CryptographicException>(() => v2Only.Unprotect(ciphertext));
    }
}
