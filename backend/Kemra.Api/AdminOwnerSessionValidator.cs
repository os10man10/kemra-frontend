using System.Security.Claims;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;

namespace Kemra.Api;

/// <summary>
/// Per-request Owner session validation. Cookie role claims are not trusted; user existence,
/// lockout/disabled state, current Owner role, and security stamp are rechecked without exposing details.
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

            var authorized = await TryAuthorizeOwnerAsync(context.Principal, userManager);
            if (!authorized.Success || authorized.User is null)
            {
                await RejectAsync(context);
                return;
            }

            // Rebuild a fresh principal from current server-side state using the supported
            // IUserClaimsPrincipalFactory; Owner is rechecked in DB. Renew the protected cookie.
            // If reconstruction fails, the catch below rejects the principal (fail closed).
            var principalFactory = services.GetRequiredService<IUserClaimsPrincipalFactory<ApplicationUser>>();
            var refreshedPrincipal = await principalFactory.CreateAsync(authorized.User);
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

        // No custom disabled flag exists; Identity lockout is the current disabled/locked-out state.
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

        // Recheck current database role membership; a stale Owner cookie role is insufficient.
        if (!await userManager.IsInRoleAsync(user, AdminRoles.Owner))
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
