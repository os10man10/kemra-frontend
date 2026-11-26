using Kemra.Api.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Kemra.Api.Endpoints;

/// <summary>Response shape for a freshly issued antiforgery request token.</summary>
public sealed record CsrfTokenResponse(string Token);

/// <summary>Admin login credentials. The password is never logged or echoed.</summary>
public sealed record LoginRequest(string Email, string Password);

/// <summary>
/// Login/logout result. A new CSRF token is deliberately not returned here; after a session
/// change the client must call the CSRF endpoint again for the current identity.
/// </summary>
public sealed record LoginResponse(bool Authenticated);

/// <summary>Minimal session probe. Deliberately carries no email, role or user identifier.</summary>
public sealed record SessionResponse(bool Authenticated);

/// <summary>
/// Cookie-based admin authentication. Login and logout are CSRF-protected; logout also
/// requires the Owner policy. No registration or account-management endpoint exists here.
/// </summary>
public static class AuthEndpoints
{
    public const string CsrfRoute = "/api/v1/admin/auth/csrf";
    public const string LoginRoute = "/api/v1/admin/auth/login";
    public const string LogoutRoute = "/api/v1/admin/auth/logout";
    public const string SessionRoute = "/api/v1/admin/auth/session";
    public const string CsrfHeaderName = "X-CSRF-TOKEN";
    public const string LoginRateLimitPolicy = "AdminLogin";

    // Fixed, non-secret values used only to make an unknown-email attempt cost about as much
    // as a real password verification. The hash is created once in-process, never stored.
    private const string DummyTimingPassword = "timing-only-not-a-real-password";
    private static readonly ApplicationUser DummyTimingUser = new()
    {
        UserName = "timing-dummy@invalid.local"
    };
    private static readonly Lazy<string> DummyTimingHash = new(() =>
        new PasswordHasher<ApplicationUser>().HashPassword(DummyTimingUser, DummyTimingPassword));

    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(CsrfRoute, (HttpContext context, IAntiforgery antiforgery) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(context);
            context.Response.Headers["Cache-Control"] = "no-store";
            return Results.Ok(new CsrfTokenResponse(tokens.RequestToken ?? string.Empty));
        })
        .WithName("GetAdminCsrfToken")
        .WithTags("AdminAuth")
        .Produces<CsrfTokenResponse>(StatusCodes.Status200OK);

        endpoints.MapPost(LoginRoute, async (
            HttpContext context,
            LoginRequest request,
            IAntiforgery antiforgery,
            SignInManager<ApplicationUser> signInManager,
            UserManager<ApplicationUser> userManager,
            IPasswordHasher<ApplicationUser> passwordHasher) =>
        {
            if (!await IsCsrfValidAsync(context, antiforgery))
            {
                return CsrfFailure();
            }

            if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrEmpty(request.Password))
            {
                return InvalidCredentials();
            }

            try
            {
                var user = await userManager.FindByEmailAsync(request.Email.Trim());
                if (user is null)
                {
                    // Spend the same password-hashing time as the wrong-password path so an
                    // unknown email cannot be detected by response timing. The failure stays
                    // the same generic 401 with no hint about which field was wrong.
                    VerifyDummyPasswordHash(passwordHasher, request.Password);
                    return InvalidCredentials();
                }

                return await SignInOwnerAsync(signInManager, userManager, user, request.Password);
            }
            catch (Exception)
            {
                // Never expose SQL, connection or identity-store details to the caller.
                return AuthenticationUnavailable();
            }
        })
        .RequireRateLimiting(LoginRateLimitPolicy)
        .WithName("AdminLogin")
        .WithTags("AdminAuth")
        .Produces<LoginResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status429TooManyRequests)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        endpoints.MapPost(LogoutRoute, async (
            HttpContext context,
            IAntiforgery antiforgery,
            SignInManager<ApplicationUser> signInManager) =>
        {
            if (!await IsCsrfValidAsync(context, antiforgery))
            {
                return CsrfFailure();
            }

            try
            {
                await signInManager.SignOutAsync();
                return Results.Ok(new LoginResponse(false));
            }
            catch (Exception)
            {
                return AuthenticationUnavailable();
            }
        })
        .RequireAuthorization(AdminPolicies.OwnerOnly)
        .WithName("AdminLogout")
        .WithTags("AdminAuth")
        .Produces<LoginResponse>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        endpoints.MapGet(SessionRoute, () =>
            Results.Ok(new SessionResponse(true)))
            .RequireAuthorization(AdminPolicies.OwnerOnly)
            .WithName("GetAdminSession")
            .WithTags("AdminAuth")
            .Produces<SessionResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        return endpoints;
    }

    /// <summary>
    /// Checks password and lockout first, then the Owner role, and only then writes the
    /// authentication cookie. Every rejection returns the same generic failure so unknown
    /// emails, wrong passwords, locked accounts and non-Owners are indistinguishable.
    /// </summary>
    public static async Task<IResult> SignInOwnerAsync(
        SignInManager<ApplicationUser> signInManager,
        UserManager<ApplicationUser> userManager,
        ApplicationUser user,
        string password)
    {
        var passwordCheck = await signInManager.CheckPasswordSignInAsync(
            user, password, lockoutOnFailure: true);
        if (!passwordCheck.Succeeded)
        {
            return InvalidCredentials();
        }

        if (!await userManager.IsInRoleAsync(user, AdminRoles.Owner))
        {
            return InvalidCredentials();
        }

        await signInManager.SignInAsync(user, isPersistent: false);
        return Results.Ok(new LoginResponse(true));
    }

    /// <summary>
    /// Verifies a submitted password against a fixed dummy hash without touching the user
    /// store. Exposed so tests can prove the timing path works with no database.
    /// </summary>
    public static PasswordVerificationResult VerifyDummyPasswordHash(
        IPasswordHasher<ApplicationUser> passwordHasher,
        string password)
    {
        ArgumentNullException.ThrowIfNull(passwordHasher);
        return passwordHasher.VerifyHashedPassword(
            DummyTimingUser, DummyTimingHash.Value, password ?? string.Empty);
    }

    private static async Task<bool> IsCsrfValidAsync(HttpContext context, IAntiforgery antiforgery)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(context);
            return true;
        }
        catch (AntiforgeryValidationException)
        {
            return false;
        }
    }

    private static IResult CsrfFailure() =>
        Results.Problem(
            statusCode: StatusCodes.Status400BadRequest,
            title: "Invalid or missing CSRF token.");

    private static IResult InvalidCredentials() =>
        Results.Problem(
            statusCode: StatusCodes.Status401Unauthorized,
            title: "Invalid credentials.");

    private static IResult AuthenticationUnavailable() =>
        Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "Authentication is temporarily unavailable.");
}
