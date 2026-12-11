using System.Security.Cryptography;
using Watchdog.Infrastructure.Security;

namespace Watchdog.Tests.Security;

public class AesTokenProtectorTests
{
    [Fact]
    public void Protect_then_Unprotect_round_trips_and_ciphertext_differs_from_plaintext()
    {
        var protector = AesTokenProtector.FromConfiguredKey(
            "MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY=");
        const string plaintext = "ring-access-token-super-secret";

        var ciphertext = protector.Protect(plaintext);

        Assert.NotEqual(plaintext, ciphertext);
        Assert.DoesNotContain(plaintext, ciphertext);
        Assert.Equal(plaintext, protector.Unprotect(ciphertext));
    }

    [Fact]
    public void Protect_is_non_deterministic_due_to_random_nonce()
    {
        var protector = AesTokenProtector.FromConfiguredKey(
            "MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY=");

        var a = protector.Protect("same-value");
        var b = protector.Protect("same-value");

        Assert.NotEqual(a, b); // different nonce each time
    }

    [Fact]
    public void Missing_key_fails_fast()
    {
        Assert.Throws<InvalidOperationException>(() => AesTokenProtector.FromConfiguredKey(null));
        Assert.Throws<InvalidOperationException>(() => AesTokenProtector.FromConfiguredKey("   "));
    }

    [Fact]
    public void Tampered_ciphertext_is_rejected()
    {
        var protector = AesTokenProtector.FromConfiguredKey(
            "MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY=");
        var ciphertext = protector.Protect("token");
        var raw = Convert.FromBase64String(ciphertext);
        raw[^1] ^= 0xFF; // flip a bit in the ciphertext/tag
        var tampered = Convert.ToBase64String(raw);

        // AuthenticationTagMismatchException derives from CryptographicException.
        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(tampered));
    }
}
