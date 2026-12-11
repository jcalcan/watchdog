namespace Watchdog.Core.Security;

/// <summary>
/// Symmetric encryption for secrets at rest (Ring access/refresh tokens). The
/// key comes from the TOKEN_ENCRYPTION_KEY environment variable, never from
/// code. Implementations must never log plaintext. Ciphertext is a self-describing
/// string safe to store in a text column.
/// </summary>
public interface ITokenProtector
{
    /// <summary>Encrypts a plaintext token, returning opaque ciphertext.</summary>
    string Protect(string plaintext);

    /// <summary>Decrypts ciphertext produced by <see cref="Protect"/>.</summary>
    string Unprotect(string ciphertext);
}
