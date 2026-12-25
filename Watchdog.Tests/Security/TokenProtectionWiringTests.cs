using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using Watchdog.Core.Security;
using Watchdog.Infrastructure;

namespace Watchdog.Tests.Security;

/// <summary>
/// Multi-key token-protection wiring (the DI path Program.cs uses): encrypt with
/// the active key, decrypt ciphertext written under a prior key, and fail closed
/// on an unknown key id or malformed config — without ever printing a key.
/// </summary>
public class TokenProtectionWiringTests
{
    private const string KeyA = "MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY="; // 32 bytes
    private const string KeyB = "YWJjZGVmMDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODk="; // 32 bytes

    private static ITokenProtector Build(IReadOnlyDictionary<int, string> keys, int activeId)
    {
        var services = new ServiceCollection();
        services.AddTokenProtection(keys, activeId);
        return services.BuildServiceProvider().GetRequiredService<ITokenProtector>();
    }

    [Fact]
    public void Encrypts_with_active_key_and_decrypts_prior_key_ciphertext()
    {
        // v1: only key 1 (KeyA) exists; encrypt a "legacy" token.
        var v1 = Build(new Dictionary<int, string> { [1] = KeyA }, activeId: 1);
        var legacy = v1.Protect("legacy-token");

        // v2: active is key 2 (KeyB), key 1 retained for decrypt.
        var v2 = Build(new Dictionary<int, string> { [1] = KeyA, [2] = KeyB }, activeId: 2);

        // Old ciphertext still decrypts via key 1...
        Assert.Equal("legacy-token", v2.Unprotect(legacy));

        // ...and a NEW encryption uses key 2 (version byte 2 + key id 2 in header).
        var raw = Convert.FromBase64String(v2.Protect("new-token"));
        var keyId = (raw[1] << 24) | (raw[2] << 16) | (raw[3] << 8) | raw[4];
        Assert.Equal(2, keyId);
        Assert.Equal("new-token", v2.Unprotect(v2.Protect("new-token")));
    }

    [Fact]
    public void Unknown_key_id_fails_closed()
    {
        var writer = Build(new Dictionary<int, string> { [1] = KeyA }, activeId: 1);
        var ciphertext = writer.Protect("secret");

        // A protector that only knows key id 2 cannot decrypt a key-id-1 ciphertext.
        var other = Build(new Dictionary<int, string> { [2] = KeyB }, activeId: 2);
        Assert.ThrowsAny<CryptographicException>(() => other.Unprotect(ciphertext));
    }

    [Fact]
    public void Malformed_key_fails_without_printing_value()
    {
        var badKey = "not-base64-and-not-64-hex-chars";
        var ex = Assert.Throws<InvalidOperationException>(
            () => Build(new Dictionary<int, string> { [1] = badKey }, activeId: 1));
        Assert.DoesNotContain(badKey, ex.Message); // never echo the key
    }

    [Fact]
    public void Active_id_absent_from_map_fails()
    {
        Assert.Throws<ArgumentException>(
            () => Build(new Dictionary<int, string> { [1] = KeyA }, activeId: 99));
    }
}
