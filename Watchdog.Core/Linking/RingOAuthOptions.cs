namespace Watchdog.Core.Linking;

/// <summary>
/// Configuration for the OAuth account-linking flow. All values come from the
/// environment/config, never from code. Secrets (client secret, token
/// encryption key) are NOT held here - they stay in the adapter / protector.
/// </summary>
public sealed class RingOAuthOptions
{
    /// <summary>Base URL of the Ring authorization server (from RING_AUTH_BASE_URL/config).</summary>
    public string? AuthorizationBaseUrl { get; set; }

    /// <summary>Public OAuth client id (RING_CLIENT_ID).</summary>
    public string? ClientId { get; set; }

    /// <summary>Public base URL of this app (APP_BASE_URL); the redirect URI derives from it.</summary>
    public string? AppBaseUrl { get; set; }
    /// <summary>
    /// HMAC signing key (RING_HMAC_SIGNATURE_KEY) used to verify the account-link
    /// nonce. Same key as webhook verification; nonce uses URL-safe Base64 (not hex).
    /// </summary>
    public string? HmacSigningKey { get; set; }

    /// <summary>Path on this app that Ring redirects back to after authorization.</summary>
    public string CallbackPath { get; set; } = "/auth/ring/callback";

    /// <summary>How long an issued CSRF state stays valid.</summary>
    public TimeSpan StateLifetime { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Refresh the access token when it is within this window of expiry.</summary>
    public TimeSpan RefreshSkew { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The full redirect URI Ring calls back (APP_BASE_URL + CallbackPath).</summary>
    public string RedirectUri =>
        $"{(AppBaseUrl ?? string.Empty).TrimEnd('/')}{CallbackPath}";
}
