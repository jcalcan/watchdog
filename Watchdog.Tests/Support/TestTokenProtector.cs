using Watchdog.Core.Security;
using Watchdog.Infrastructure.Security;

namespace Watchdog.Tests.Support;

/// <summary>Builds an <see cref="AesTokenProtector"/> with a fixed 32-byte test key.</summary>
public static class TestTokenProtector
{
    // A deterministic 32-byte key (Base64) used ONLY in tests. Production reads
    // the key from TOKEN_ENCRYPTION_KEY; there is no such key in product code.
    private const string TestKeyBase64 = "MDEyMzQ1Njc4OWFiY2RlZjAxMjM0NTY3ODlhYmNkZWY=";

    public static ITokenProtector Create() => AesTokenProtector.FromConfiguredKey(TestKeyBase64);
}
