using Watchdog.Core.Accounts;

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

    public async Task InvokeAsync(HttpContext context, IdentityService identity, CurrentSession current)
    {
        if (context.Request.Cookies.TryGetValue(SessionCookie.Name, out var raw) &&
            !string.IsNullOrWhiteSpace(raw))
        {
            current.Session = await identity.ResolveSessionAsync(raw, context.RequestAborted);
        }

        await _next(context);
    }
}
