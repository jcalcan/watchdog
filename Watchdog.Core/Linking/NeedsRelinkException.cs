namespace Watchdog.Core.Linking;

/// <summary>
/// Thrown when a token refresh fails and the link now requires the user to
/// re-authorize. The link's needs_relink flag has been persisted; callers
/// surface this to the UI instead of treating it as a transient error.
/// </summary>
public sealed class NeedsRelinkException : Exception
{
    public NeedsRelinkException(Guid linkId)
        : base($"Account link {linkId} needs re-linking.")
    {
        LinkId = linkId;
    }

    public NeedsRelinkException(Guid linkId, Exception innerException)
        : base($"Account link {linkId} needs re-linking.", innerException)
    {
        LinkId = linkId;
    }

    public Guid LinkId { get; }
}
