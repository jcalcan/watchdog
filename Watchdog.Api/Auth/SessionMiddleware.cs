using Watchdog.Core.Accounts;
using Watchdog.Core.Caregivers;

namespace Watchdog.Api.Auth;

/// <summary>
/// Resolves the session cookie into <see cref="CurrentSession"/> for the request.
/// It only populates the scoped holder; it does not reject anything. Endpoints
/// opt into enforcement with <see cref="RequireSessionAttribute"/>.
/// </summary>
public sealed class SessionMiddleware
{
    private readonly RequestDelegate _next;
    public SessionMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(
        HttpContext context, IdentityService identity, CurrentSession current,
        ICaregiverStore caregivers)
    {
        if (context.Request.Cookies.TryGetValue(SessionCookie.Name, out var raw) &&
            !string.IsNullOrWhiteSpace(raw))
        {
            current.Session = await identity.ResolveSessionAsync(raw, context.RequestAborted);
            if (current.Session is not null)
            {
                // Per-request membership check: owner revoke / permission
                // changes take effect immediately, not at next sign-in.
                current.Membership = await caregivers.GetMembershipAsync(
                    current.Session.UserId, current.Session.HouseholdId, context.RequestAborted);
                if (current.Membership is null || !current.Membership.IsActive)
                {
                    current.Session = null;
                    current.Membership = null;
                }
            }
        }

        await _next(context);
    }
}
