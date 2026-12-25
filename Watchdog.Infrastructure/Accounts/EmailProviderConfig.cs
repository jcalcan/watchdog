namespace Watchdog.Infrastructure.Accounts;

/// <summary>
/// Email provider configuration read from env/config (names only; no values in
/// code). Passed to AddIdentity so the composition root can pick and validate a
/// provider. When <see cref="Provider"/> is "ses", the SES sender is wired and
/// startup fails closed if required SES config is missing.
/// </summary>
public sealed class EmailProviderConfig
{
    /// <summary>EMAIL_PROVIDER (e.g. "ses"). Null/empty means none configured.</summary>
    public string? Provider { get; set; }

    /// <summary>AWS_REGION (required for SES).</summary>
    public string? AwsRegion { get; set; }

    /// <summary>EMAIL_FROM_ADDRESS — a verified SES identity (required for SES).</summary>
    public string? FromAddress { get; set; }

    /// <summary>EMAIL_FROM_NAME — optional display name.</summary>
    public string? FromName { get; set; }
}
