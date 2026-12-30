namespace Watchdog.Core.Linking;

/// <summary>
/// Thrown when a token refresh (or a Ring call during refresh) fails for a
/// reason that is NOT a definitive rejection of the refresh token: a Ring 5xx,
/// a 429, a network error, or a timeout. The link is left healthy (NOT marked
/// needs_relink) so a later attempt can recover. Callers surface this as a
/// temporary error ("try again"), never as "reconnect your account".
/// </summary>
public sealed class TransientLinkException : Exception
{
    public TransientLinkException(Guid linkId, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        LinkId = linkId;
    }

    public Guid LinkId { get; }
}
