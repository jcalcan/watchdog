using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Watchdog.Core.Domain;

namespace Watchdog.Api.Auth;

public enum CaregiverPermission { Alerts, Health, Vault }

/// <summary>Owner-only endpoint. Caregivers (view-only) get 403.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class RequireOwnerAttribute : Attribute, IAuthorizationFilter
{
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var current = context.HttpContext.RequestServices.GetService(typeof(CurrentSession)) as CurrentSession;
        if (current?.Membership is null || current.Membership.Role != HouseholdRole.Owner)
        {
            context.Result = new ObjectResult(new ProblemDetails
            {
                Title = "Owner only",
                Detail = "Caregiver access is view only. The household owner controls this setting.",
                Status = StatusCodes.Status403Forbidden,
            }) { StatusCode = StatusCodes.Status403Forbidden };
        }
    }
}

/// <summary>Endpoint requires an owner, or a caregiver whose owner-granted permission covers it.</summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class RequireCaregiverPermissionAttribute : Attribute, IAuthorizationFilter
{
    private readonly CaregiverPermission _permission;
    public RequireCaregiverPermissionAttribute(CaregiverPermission permission) => _permission = permission;

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var current = context.HttpContext.RequestServices.GetService(typeof(CurrentSession)) as CurrentSession;
        var member = current?.Membership;
        var allowed = member is not null && member.IsActive && _permission switch
        {
            CaregiverPermission.Alerts => member.Permissions.CanViewAlerts,
            CaregiverPermission.Health => member.Permissions.CanViewHealth,
            CaregiverPermission.Vault => member.Permissions.CanViewVault,
            _ => false,
        };
        if (!allowed)
        {
            context.Result = new ObjectResult(new ProblemDetails
            {
                Title = "Not shared with you",
                Detail = "The household owner has not shared this with your caregiver account.",
                Status = StatusCodes.Status403Forbidden,
            }) { StatusCode = StatusCodes.Status403Forbidden };
        }
    }
}
