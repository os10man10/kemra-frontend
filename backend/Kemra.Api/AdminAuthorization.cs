using System.Security.Claims;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;

namespace Kemra.Api;

/// <summary>
/// Single source of truth for the launch admin role. The role is referenced by the
/// authorization policy; it is never created or assigned by this schema/auth slice.
/// </summary>
public static class AdminRoles
{
    public const string Owner = "Owner";
}

/// <summary>Name of the single launch policy that guards future admin endpoints.</summary>
public static class AdminPolicies
{
    public const string OwnerOnly = "AdminOwnerOnly";
}

/// <summary>Requires one named permission from <see cref="AdminPermissions"/>.</summary>
public sealed class PermissionRequirement(string permission) : IAuthorizationRequirement
{
    public string Permission { get; } = permission;
}

/// <summary>
/// Succeeds when the principal is Owner (full control, PH02 acceptance) or carries the required
/// permission claim. Deny by default: no role and no matching claim means no access.
/// </summary>
public sealed class PermissionAuthorizationHandler : AuthorizationHandler<PermissionRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        if (context.User.IsInRole(AdminRoles.Owner)
            || context.User.HasClaim(claim =>
                string.Equals(claim.Type, AdminPermissions.ClaimType, StringComparison.OrdinalIgnoreCase)
                && string.Equals(claim.Value, requirement.Permission, StringComparison.OrdinalIgnoreCase)))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// Reads currently stored permission claims (user claims plus claims of the user's roles)
/// from the identity stores. Used at login and on every request so revocation is immediate;
/// cookie claims alone are never trusted for these checks.
/// </summary>
public static class PermissionClaimChecks
{
    public static async Task<IReadOnlyList<Claim>> GetPermissionClaimsAsync(
        ApplicationUser user,
        UserManager<ApplicationUser> userManager,
        RoleManager<ApplicationRole>? roleManager = null)
    {
        var result = new List<Claim>();

        void AddIfCatalogPermission(Claim claim)
        {
            if (!string.Equals(claim.Type, AdminPermissions.ClaimType, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var catalogValue = AdminPermissions.All.FirstOrDefault(permission =>
                string.Equals(permission, claim.Value, StringComparison.OrdinalIgnoreCase));
            if (catalogValue is null)
            {
                return;
            }

            if (!result.Any(existing =>
                string.Equals(existing.Value, catalogValue, StringComparison.OrdinalIgnoreCase)))
            {
                result.Add(new Claim(AdminPermissions.ClaimType, catalogValue));
            }
        }

        foreach (var claim in await userManager.GetClaimsAsync(user))
        {
            AddIfCatalogPermission(claim);
        }

        if (roleManager is not null)
        {
            foreach (var roleName in await userManager.GetRolesAsync(user))
            {
                var role = await roleManager.FindByNameAsync(roleName);
                if (role is null)
                {
                    continue;
                }

                foreach (var claim in await roleManager.GetClaimsAsync(role))
                {
                    AddIfCatalogPermission(claim);
                }
            }
        }

        return result;
    }

    public static async Task<bool> HasAnyPermissionAsync(
        ApplicationUser user,
        UserManager<ApplicationUser> userManager,
        RoleManager<ApplicationRole>? roleManager = null) =>
        (await GetPermissionClaimsAsync(user, userManager, roleManager)).Count > 0;
}
