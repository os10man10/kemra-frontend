using System.Security.Claims;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;

namespace Kemra.Api;

/// <summary>
/// Per-request session validation. Cookie role claims are not trusted; user existence,
/// lockout/disabled state, current Owner role and security stamp are rechecked in the database.
/// Invalid/unknown/locked-out/non-Owner/stale sessions are rejected (401); nothing is exposed.
/// </summary>
public static class AdminOwnerSessionValidator
{
    public static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        try
        {
            // Resolve dependencies inside the fail-closed boundary; a missing/failed UserManager
            // (or other validator dependency) must never leave an authenticated principal in place.
            var services = context.HttpContext.RequestServices;
            var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();

            // Cookie validation verifies a real, non-locked-out user with a matching security
            // stamp AND current server-side Owner membership. No cookie claim is sufficient.
            var session = await TryValidateSessionAsync(context.Principal, userManager);
            if (!session.Success || session.User is null)
            {
                await RejectAsync(context);
                return;
            }

            var roleManager = services.GetService<RoleManager<ApplicationRole>>();
            var isOwner = await userManager.IsInRoleAsync(session.User, AdminRoles.Owner);
            var permissionClaims = await PermissionClaimChecks.GetPermissionClaimsAsync(
                session.User, userManager, roleManager);

            // Owner keeps full access; any other admin needs at least one currently stored
            // permission claim. Revoking the last permission therefore revokes the session
            // on the very next request (fail closed via the catch below / RejectAsync).
            if (!isOwner && permissionClaims.Count == 0)
            {
                await RejectAsync(context);
                return;
            }

            // Rebuild a fresh principal from current server-side state using the supported
            // IUserClaimsPrincipalFactory; roles are rechecked in DB. Renew the protected cookie.
            // If reconstruction fails, the catch below rejects the principal (fail closed).
            var principalFactory = services.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>();
            var refreshedPrincipal = await principalFactory.CreateAsync(session.User);

            // The default principal factory does not surface role permission claims, so add the
            // freshly read catalog permissions explicitly (deduplicated) for the policy handler.
            var primaryIdentity = refreshedPrincipal.Identities.FirstOrDefault();
            if (primaryIdentity is not null)
            {
                foreach (var claim in permissionClaims)
                {
                    if (!primaryIdentity.HasClaim(existing =>
                        string.Equals(existing.Type, claim.Type, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(existing.Value, claim.Value, StringComparison.OrdinalIgnoreCase)))
                    {
                        primaryIdentity.AddClaim(claim);
                    }
                }
            }

            context.ReplacePrincipal(refreshedPrincipal);
            context.ShouldRenew = true;
        }
        catch (Exception)
        {
            // Fail closed on identity-store errors; no database/secret details are emitted.
            await RejectAsync(context);
        }
    }

    public static async Task<bool> IsAuthorizedOwnerAsync(
        ClaimsPrincipal? principal,
        UserManager<ApplicationUser> userManager)
    {
        return (await TryAuthorizeOwnerAsync(principal, userManager)).Success;
    }

    public static async Task<(bool Success, ApplicationUser? User)> TryAuthorizeOwnerAsync(
        ClaimsPrincipal? principal,
        UserManager<ApplicationUser> userManager)
    {
        // Full Owner check: valid session AND current database Owner role. Used for Owner-only
        // operations; non-Owners are still rejected here. Session-only validation is separate.
        var session = await TryValidateSessionAsync(principal, userManager);
        if (!session.Success || session.User is null)
        {
            return (false, null);
        }

        // Recheck current database role membership; a stale Owner cookie role is insufficient.
        if (!await userManager.IsInRoleAsync(session.User, AdminRoles.Owner))
        {
            return (false, null);
        }

        return (true, session.User);
    }

    /// <summary>
    /// Session-only validation (NO Owner-role check): authenticated + known user + not locked
    /// out + matching security stamp. Owner enforcement is left to the authorization policy.
    /// </summary>
    public static async Task<(bool Success, ApplicationUser? User)> TryValidateSessionAsync(
        ClaimsPrincipal? principal,
        UserManager<ApplicationUser> userManager)
    {
        if (principal?.Identity?.IsAuthenticated != true)
        {
            return (false, null);
        }

        var userIdClaimType = userManager.Options.ClaimsIdentity.UserIdClaimType;
        var userId = principal.FindFirstValue(userIdClaimType);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return (false, null);
        }

        var user = await userManager.FindByIdAsync(userId);
        if (user is null)
        {
            return (false, null);
        }

        // PH02 Batch 4: an administratively disabled account loses its session immediately,
        // independently of lockout state. Identity lockout remains the failed-login state.
        if (!user.IsEnabled)
        {
            return (false, null);
        }

        if (user.LockoutEnabled && await userManager.IsLockedOutAsync(user))
        {
            return (false, null);
        }

        // Security-stamp changes invalidate old cookies; do not rely on expiration or role claims alone.
        var cookieSecurityStamp = principal.FindFirstValue(userManager.Options.ClaimsIdentity.SecurityStampClaimType);
        var currentSecurityStamp = await userManager.GetSecurityStampAsync(user);
        if (string.IsNullOrEmpty(cookieSecurityStamp)
            || string.IsNullOrEmpty(currentSecurityStamp)
            || !string.Equals(cookieSecurityStamp, currentSecurityStamp, StringComparison.Ordinal))
        {
            return (false, null);
        }

        return (true, user);
    }

    private static async Task RejectAsync(CookieValidatePrincipalContext context)
    {
        context.RejectPrincipal();
        try
        {
            await context.HttpContext.SignOutAsync(context.Scheme.Name);
        }
        catch (Exception)
        {
            // Principal is already rejected; do not leak auth-store/sign-out details.
        }
    }
}
