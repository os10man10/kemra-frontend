using System.Security.Claims;
using System.Text.Encodings.Web;
using Kemra.Api;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kemra.Api.Tests;

/// <summary>
/// Harness-only authentication scheme. It never touches Identity stores or a database.
/// No X-Test-Role/X-Test-Permission header means "no identity"; a role header creates a test
/// principal, and a comma-separated permission header adds permission claims to it.
/// </summary>
public sealed class TestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "TestAdmin";
    public const string RoleHeader = "X-Test-Role";
    public const string PermissionHeader = "X-Test-Permission";
    public const string UserIdHeader = "X-Test-User-Id";

    public TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : base(options, logger, encoder)
    {
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var role = Request.Headers[RoleHeader].ToString();
        var permissions = Request.Headers[PermissionHeader].ToString();
        if (string.IsNullOrWhiteSpace(role) && string.IsNullOrWhiteSpace(permissions))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var identity = new ClaimsIdentity(Scheme.Name);
        var userIdHeader = Request.Headers[UserIdHeader].ToString();
        identity.AddClaim(new Claim(ClaimTypes.NameIdentifier,
            int.TryParse(userIdHeader, out var parsedUserId) && parsedUserId > 0 ? parsedUserId.ToString() : "1"));
        identity.AddClaim(new Claim(ClaimTypes.Name, "test-user"));
        if (!string.IsNullOrWhiteSpace(role))
        {
            identity.AddClaim(new Claim(ClaimTypes.Role, role));
        }

        foreach (var permission in permissions.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            identity.AddClaim(new Claim(AdminPermissions.ClaimType, permission));
        }
        var principal = new ClaimsPrincipal(identity);

        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    }
}
