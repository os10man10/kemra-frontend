using System.Threading.RateLimiting;
using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace Kemra.Api;

/// <summary>
/// Builds the Kemra API application. Kept in one place so the local smoke test
/// exercises exactly the same pipeline as <c>Program.cs</c>.
/// </summary>
public static class KemraApi
{
    public const string CorsPolicyName = "KemraFrontend";

    /// <summary>Minimum admin password length, shared with the local Owner provisioning command.</summary>
    public const int AdminPasswordMinimumLength = 12;

    /// <summary>Admin session lifetime. Sliding renewal is enabled so an active owner is not logged out mid-task.</summary>
    public static readonly TimeSpan AdminSessionLifetime = TimeSpan.FromHours(8);

    public static WebApplication CreateApp(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);

        // OpenAPI document for this ASP.NET Core 10 Web API template.
        builder.Services.AddOpenApi(options => options.AddSchemaTransformer<OptionalOpenApiSchemaTransformer>());
        builder.Services.AddProblemDetails();

        // Presence-aware JSON Merge Patch: Optional<T> distinguishes absent vs explicit null vs value.
        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.Converters.Add(new OptionalJsonConverterFactory()));

        // The SPA fetches a request token and sends it back in this header. The cookie is
        // HttpOnly because the token is delivered in the response body, not read by scripts.
        builder.Services.AddAntiforgery(options =>
        {
            options.HeaderName = AuthEndpoints.CsrfHeaderName;
            options.Cookie.Name = ".Kemra.Antiforgery";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
                ? CookieSecurePolicy.SameAsRequest
                : CookieSecurePolicy.Always;
        });

        // The SQL Server provider is configured here, but no connection string is stored in
        // the repository. Supply ConnectionStrings:Kemra later through environment variables
        // or user secrets before any endpoint actually queries the database.
        builder.Services.AddDbContext<KemraDbContext>(options =>
        {
            var connectionString = builder.Configuration.GetConnectionString("Kemra");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                options.UseSqlServer();
            }
            else
            {
                options.UseSqlServer(connectionString);
            }
        });

        var allowedOrigins = builder.Configuration
            .GetSection("Cors:AllowedOrigins")
            .Get<string[]>() ?? [];

        builder.Services.AddCors(options =>
        {
            options.AddPolicy(CorsPolicyName, policy =>
            {
                if (allowedOrigins.Length > 0)
                {
                    policy.WithOrigins(allowedOrigins)
                        .AllowAnyHeader()
                        .AllowAnyMethod()
                        .AllowCredentials();
                }
            });
        });

        // Identity services are registered here but no connection is opened. Real sign-in,
        // user/role reads and security-stamp validation will require the applied migrations.
        builder.Services
            .AddIdentityCore<ApplicationUser>(options =>
            {
                // Lockout is enforced by SignInManager when lockoutOnFailure is true.
                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
                options.Password.RequiredLength = AdminPasswordMinimumLength;
            })
            .AddRoles<ApplicationRole>()
            .AddEntityFrameworkStores<KemraDbContext>()
            .AddSignInManager();

        // SignInManager defaults to IdentityConstants.ApplicationScheme, so the cookie and
        // the default authenticate/challenge/sign-in schemes must all use that same name.
        builder.Services.AddAuthentication(IdentityConstants.ApplicationScheme)
            .AddCookie(IdentityConstants.ApplicationScheme, options =>
            {
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Lax;
                options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
                    ? CookieSecurePolicy.SameAsRequest
                    : CookieSecurePolicy.Always;
                options.ExpireTimeSpan = AdminSessionLifetime;
                options.SlidingExpiration = true;
                options.Events.OnRedirectToLogin = context =>
                    WriteApiProblemAsync(context.HttpContext, StatusCodes.Status401Unauthorized, "Unauthorized");
                options.Events.OnRedirectToAccessDenied = context =>
                    WriteApiProblemAsync(context.HttpContext, StatusCodes.Status403Forbidden, "Forbidden");
            });

        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy(AdminPolicies.OwnerOnly, policy =>
                policy.RequireRole(AdminRoles.Owner));
        });

        // Per-IP fixed window for the login route. The rate limiter runs before the endpoint,
        // so failed and rejected attempts both count toward the limit.
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(AuthEndpoints.LoginRateLimitPolicy, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 5,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }));
        });

        var app = builder.Build();

        // The OpenAPI document is a local development aid, not a public production endpoint.
        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
        }

        if (allowedOrigins.Length > 0)
        {
            app.UseCors(CorsPolicyName);
        }

        app.UseExceptionHandler();
        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapHealthEndpoints();
        app.MapCatalogEndpoints();
        app.MapAuthEndpoints();
        app.MapAdminCatalogEndpoints();

        return app;
    }

    /// <summary>Writes a Problem Details response instead of a login-page redirect for API clients.</summary>
    private static async Task WriteApiProblemAsync(HttpContext context, int statusCode, string title)
    {
        var problemDetails = new ProblemDetails { Status = statusCode, Title = title };
        context.Response.StatusCode = statusCode;
        var problemDetailsService = context.RequestServices?.GetService<IProblemDetailsService>();
        if (problemDetailsService is null)
        {
            return;
        }

        await problemDetailsService.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = problemDetails
        });
    }
}
