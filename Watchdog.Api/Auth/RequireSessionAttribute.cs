using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Watchdog.Api.Auth;

/// <summary>
/// Authorization filter for endpoints that require a signed-in session. Rejects
/// unauthenticated requests with 401. On state-changing verbs (POST/PUT/PATCH/
/// DELETE) it also enforces a double-submit CSRF check: the
/// <see cref="SessionCookie.CsrfHeaderName"/> header must match the
/// <see cref="SessionCookie.CsrfCookieName"/> cookie, else 403.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class RequireSessionAttribute : Attribute, IAuthorizationFilter
{
    private static readonly HashSet<string> StateChanging =
        new(StringComparer.OrdinalIgnoreCase) { "POST", "PUT", "PATCH", "DELETE" };

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var current = context.HttpContext.RequestServices.GetService(typeof(CurrentSession)) as CurrentSession;
        if (current is null || !current.IsAuthenticated)
        {
            context.Result = new UnauthorizedObjectResult(new ProblemDetails
            {
                Title = "Authentication required",
                Detail = "Sign in to access this resource.",
                Status = StatusCodes.Status401Unauthorized,
            });
            return;
        }

        if (StateChanging.Contains(context.HttpContext.Request.Method))
        {
            var header = context.HttpContext.Request.Headers[SessionCookie.CsrfHeaderName].ToString();
            context.HttpContext.Request.Cookies.TryGetValue(SessionCookie.CsrfCookieName, out var cookie);
            if (string.IsNullOrEmpty(header) || string.IsNullOrEmpty(cookie) ||
                !CryptographicEquals(header, cookie))
            {
                context.Result = new ObjectResult(new ProblemDetails
                {
                    Title = "CSRF validation failed",
                    Detail = "Missing or mismatched CSRF token.",
                    Status = StatusCodes.Status403Forbidden,
                })
                { StatusCode = StatusCodes.Status403Forbidden };
            }
        }
    }

    private static bool CryptographicEquals(string a, string b)
    {
        var ba = System.Text.Encoding.UTF8.GetBytes(a);
        var bb = System.Text.Encoding.UTF8.GetBytes(b);
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(ba, bb);
    }
}
