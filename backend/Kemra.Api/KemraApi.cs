using System.Net;
using System.Threading.RateLimiting;
using Kemra.Api.Data;
using Kemra.Api.Endpoints;
using Kemra.Api.Models;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Kemra.Api;

/// <summary>
/// Builds the Kemra API application. Kept in one place so the local smoke test
/// exercises exactly the same pipeline as <c>Program.cs</c>.
/// </summary>
public static class KemraApi
{
    public const string CorsPolicyName = "KemraFrontend";

    /// <summary>
    /// CORS origins actually applied. Explicit configuration always wins. In
    /// Development only, an empty/missing configuration (e.g. the API launched
    /// from a working directory where appsettings.Development.json was not
    /// loaded) falls back to the four local Vite origins so the storefront dev
    /// origins are never silently blocked. Production gets no fallback.
    /// </summary>
    public static string[] ResolveCorsOrigins(string? environmentName, string[]? configuredOrigins)
    {
        if (configuredOrigins is { Length: > 0 }) return configuredOrigins;
        return string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase)
            ? ["http://localhost:5173", "http://127.0.0.1:5173", "http://localhost:4173", "http://127.0.0.1:4173"]
            : [];
    }

    /// <summary>Minimum admin password length, shared with the local Owner provisioning command.</summary>
    public const int AdminPasswordMinimumLength = 12;

    /// <summary>Admin session lifetime. Sliding renewal is enabled so an active owner is not logged out mid-task.</summary>
    public static readonly TimeSpan AdminSessionLifetime = TimeSpan.FromHours(8);

    /// <summary>
    /// Registers the SQL Server DbContext. Shared by the web pipeline and the
    /// production Owner-provisioning CLI so both use identical provider configuration.
    /// Registering services never opens a connection.
    /// </summary>
    public static IServiceCollection AddKemraDatabase(IServiceCollection services, string connectionString)
    {
        services.AddDbContext<KemraDbContext>(options =>
        {
            options.UseSqlServer(connectionString);
        });
        return services;
    }

    /// <summary>
    /// Registers Identity stores, password/lockout policy and stamp validation.
    /// Shared by the web pipeline and the production Owner-provisioning CLI so the
    /// provisioning command enforces exactly the same policy as runtime sign-in.
    /// </summary>
    public static IServiceCollection ConfigureKemraIdentity(IServiceCollection services)
    {
        // Framework security-stamp revalidation supplements (and does not replace) Kemra's
        // per-request user/lockout/Owner/stamp checks. Revalidate changed stamps periodically;
        // a short interval bounds how long an already-open cookie can retain stale claims.
        services.TryAddScoped<ISecurityStampValidator, SecurityStampValidator<ApplicationUser>>();
        services.Configure<SecurityStampValidatorOptions>(options =>
        {
            options.ValidationInterval = TimeSpan.FromMinutes(5);
        });

        services
            .AddIdentityCore<ApplicationUser>(options =>
            {
                // Lockout is enforced by SignInManager when lockoutOnFailure is true.
                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
                options.Password.RequireDigit = true;
                options.Password.RequireLowercase = true;
                options.Password.RequireUppercase = true;
                options.Password.RequireNonAlphanumeric = true;
                options.Password.RequiredUniqueChars = 1;
                options.Password.RequiredLength = AdminPasswordMinimumLength;
            })
            .AddRoles<ApplicationRole>()
            .AddEntityFrameworkStores<KemraDbContext>()
            .AddSignInManager();
        return services;
    }

    public static WebApplication CreateApp(
        string[] args,
        Action<IServiceCollection>? configureServices = null,
        Action<IWebHostBuilder>? configureWebHost = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        // Global request-body ceiling for JSON/admin endpoints; the media upload route
        // raises its own explicit per-endpoint limit (52 MiB) via request-size attributes.
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 2 * 1024 * 1024);
        configureWebHost?.Invoke(builder.WebHost);

        if (builder.Environment.IsProduction())
        {
            ValidateProductionAllowedHosts(builder.Configuration["AllowedHosts"]);
        }

        ConfigureDataProtection(builder.Services, builder.Configuration, builder.Environment);

        // One-year HSTS including subdomains (honored by UseHsts in non-Development).
        // Preload deliberately not enabled (requires domain-level verification).
        builder.Services.AddHsts(options =>
        {
            options.MaxAge = TimeSpan.FromDays(365);
            options.IncludeSubDomains = true;
        });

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
        // the repository. ConnectionStrings:Kemra must be explicitly configured through
        // environment variables, user secrets, or safe test configuration; no no-argument
        // UseSqlServer() fallback is permitted. No connection is opened here.
        var kemraConnectionString = builder.Configuration.GetConnectionString("Kemra");
        if (string.IsNullOrWhiteSpace(kemraConnectionString))
        {
            // Fail fast; never emit the connection string.
            throw new InvalidOperationException(
                builder.Environment.IsProduction()
                    ? "Production requires ConnectionStrings:Kemra."
                    : "ConnectionStrings:Kemra must be explicitly configured; no fallback connection string is used.");
        }

        AddKemraDatabase(builder.Services, kemraConnectionString);

        builder.Services.AddScoped<IDatabaseReadinessProbe, KemraDatabaseReadinessProbe>();

        // Media: persistent binary storage OUTSIDE the DB; config-driven provider. No cloud invented.
        builder.Services.Configure<Kemra.Api.Media.MediaStorageOptions>(builder.Configuration.GetSection(Kemra.Api.Media.MediaStorageOptions.Section));
        var mediaOptions = new Kemra.Api.Media.MediaStorageOptions();
        builder.Configuration.GetSection(Kemra.Api.Media.MediaStorageOptions.Section).Bind(mediaOptions);
        builder.Services.AddSingleton<Kemra.Api.Media.IMediaStorageProvider>(_ => Kemra.Api.Media.MediaStorageProviderFactory.Create(mediaOptions, builder.Configuration, builder.Environment.EnvironmentName));

        var configuredOrigins = builder.Configuration
            .GetSection("Cors:AllowedOrigins")
            .Get<string[]>() ?? [];
        var allowedOrigins = ResolveCorsOrigins(builder.Environment.EnvironmentName, configuredOrigins);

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
        // Framework security-stamp revalidation supplements (and does not replace) Kemra's
        // per-request user/lockout/Owner/stamp checks. Revalidate changed stamps periodically;
        // a short interval bounds how long an already-open cookie can retain stale claims.
        ConfigureKemraIdentity(builder.Services);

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
                options.Events.OnValidatePrincipal = async context =>
                {
                    // ASP.NET Core rechecks changed security stamps at SecurityStampValidatorOptions.ValidationInterval.
                    await SecurityStampValidator.ValidatePrincipalAsync(context);
                    // Kemra rechecks user existence, lockout, current Owner, claims and stamp on EVERY request;
                    // cookie role claims are never trusted. Reject + sign out when any check fails.
                    await AdminOwnerSessionValidator.ValidateAsync(context);
                };
                options.Events.OnRedirectToLogin = context =>
                    WriteApiProblemAsync(context.HttpContext, StatusCodes.Status401Unauthorized, "Unauthorized");
                options.Events.OnRedirectToAccessDenied = context =>
                    WriteApiProblemAsync(context.HttpContext, StatusCodes.Status403Forbidden, "Forbidden");
            });

        builder.Services.AddAuthorization(options =>
        {
            // Deny-by-default: any endpoint without explicit authorization metadata
            // requires an authenticated user. Public routes opt out via AllowAnonymous.
            options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
            options.AddPolicy(AdminPolicies.OwnerOnly, policy =>
                policy.RequireRole(AdminRoles.Owner));
            foreach (var permission in AdminPermissions.All)
            {
                options.AddPolicy(permission, policy => policy.Requirements.Add(new PermissionRequirement(permission)));
            }
        });
        builder.Services.AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>();

        // Login uses a chained per-IP + service-wide fixed window. The rate limiter runs
        // before endpoint validation/CSRF, so failed and rejected attempts both count.
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // Keep the endpoint's AdminLogin policy marker; CreateLoginRateLimiter owns acquisition.
            options.AddPolicy(
                AuthEndpoints.LoginRateLimitPolicy,
                _ => RateLimitPartition.GetNoLimiter<string>("admin-login-handled-by-chained-global-limiter"));
            options.GlobalLimiter = CreateLoginRateLimiter();
            options.AddPolicy("GuestCheckout", context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 8,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }));
            // Public reads are generous but bounded per client; shared proxies need correct forwarding.
            options.AddPolicy(CatalogEndpoints.CatalogRateLimitPolicy, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 120,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }));
        });

        ConfigureForwardedHeaders(builder.Services, builder.Configuration);

        // Test-only/safe hook to register or replace services BEFORE building the app; production
        // callers omit it. No production security check is weakened by this optional callback.
        configureServices?.Invoke(builder.Services);

        var app = builder.Build();

        // Baseline security headers on every response, including errors, 429s and auth rejection.
        app.Use(async (context, next) =>
        {
            context.Response.OnStarting(() =>
            {
                context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                context.Response.Headers["X-Frame-Options"] = "DENY";
                context.Response.Headers["Referrer-Policy"] = "no-referrer";
                if (context.Request.Path.StartsWithSegments(
                        AdminEndpointGroups.AdminPrefix,
                        StringComparison.OrdinalIgnoreCase))
                {
                    context.Response.Headers.CacheControl = "no-store";
                }

                return Task.CompletedTask;
            });
            await next();
        });

        // Exception handling wraps all downstream middleware and endpoints so any error produces
        // unified ProblemDetails. No exception details are exposed.
        app.UseExceptionHandler();

        // Forwarded headers must run before middleware that depends on request scheme or client IP.
        // Only explicitly configured trusted proxies/networks are honored beyond loopback defaults.
        app.UseForwardedHeaders();

        if (!app.Environment.IsDevelopment())
        {
            // Production transport policy: HTTPS only with a one-year HSTS policy covering
            // subdomains. Preload deliberately not enabled (requires domain-level verification).
            app.UseHsts();
            app.UseHttpsRedirection();
        }

        // The OpenAPI document is a local development aid, not a public production endpoint.
        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi().AllowAnonymous();
        }

        // Admin authentication responses (success + errors, CSRF, login/logout/session) must never be cached.
        app.UseWhen(
            context => context.Request.Path.StartsWithSegments(
                AdminEndpointGroups.AdminPrefix + "/auth",
                StringComparison.OrdinalIgnoreCase),
            adminAuth => adminAuth.Use(async (context, next) =>
            {
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers.CacheControl = "no-store";
                    return Task.CompletedTask;
                });
                await next();
            }));

        // Admin Catalog responses (success, validation, conflict, precondition, auth, 204) must never be cached.
        app.UseWhen(
            context => context.Request.Path.StartsWithSegments(
                AdminCatalogEndpoints.AdminCatalogGroupRoute,
                StringComparison.OrdinalIgnoreCase),
            adminCatalog => adminCatalog.Use(async (context, next) =>
            {
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers.CacheControl = "no-store";
                    return Task.CompletedTask;
                });
                await next();
            }));

        app.UseWhen(
            context => context.Request.Path.StartsWithSegments("/api/v1/admin/orders", StringComparison.OrdinalIgnoreCase)
                || context.Request.Path.StartsWithSegments("/api/v1/orders", StringComparison.OrdinalIgnoreCase)
                || context.Request.Path.StartsWithSegments("/api/v1/discounts", StringComparison.OrdinalIgnoreCase),
            orders => orders.Use(async (context, next) =>
            {
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers.CacheControl = "no-store";
                    return Task.CompletedTask;
                });
                await next();
            }));

        if (allowedOrigins.Length > 0)
        {
            app.UseCors(CorsPolicyName);
        }

        app.UseRateLimiter();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapHealthEndpoints();
        app.MapCatalogEndpoints();
        app.MapStoreSettingsEndpoints();
        app.MapMediaEndpoints();
        app.MapBannerEndpoints();
        app.MapPublicBannerEndpoints();
        app.MapAuthEndpoints();
app.MapAdminUsersEndpoints();
        app.MapAdminCatalogEndpoints();
app.MapCustomersEndpoints();
app.MapSuppliersEndpoints();

        return app;
    }

    public const int LoginPerIpPermitLimit = 5;
    public const int LoginGlobalPermitLimit = 30;

    /// <summary>
    /// Chained login limiter: 5 requests/minute per remote IP AND 30 requests/minute
    /// across every IP. Conditional no-limiter partitions leave all non-login traffic unaffected.
    /// </summary>
    public static PartitionedRateLimiter<HttpContext> CreateLoginRateLimiter()
    {
        var perIpLogin = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        {
            if (!IsLoginRequest(context)) return RateLimitPartition.GetNoLimiter<string>("not-login");
            return RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                factory: _ => NewLoginWindow(LoginPerIpPermitLimit));
        });

        var globalLogin = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        {
            if (!IsLoginRequest(context)) return RateLimitPartition.GetNoLimiter<string>("not-login");
            return RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: "all-ips",
                factory: _ => NewLoginWindow(LoginGlobalPermitLimit));
        });

        return PartitionedRateLimiter.CreateChained(perIpLogin, globalLogin);
    }

    private static FixedWindowRateLimiterOptions NewLoginWindow(int permitLimit) => new()
    {
        PermitLimit = permitLimit,
        Window = TimeSpan.FromMinutes(1),
        QueueLimit = 0,
        AutoReplenishment = true
    };

    private static bool IsLoginRequest(HttpContext context) =>
        HttpMethods.IsPost(context.Request.Method)
        && string.Equals(context.Request.Path.Value, AuthEndpoints.LoginRoute, StringComparison.OrdinalIgnoreCase);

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

    /// <summary>Production requires explicit host filtering; no wildcard host is accepted.</summary>
    private static void ValidateProductionAllowedHosts(string? allowedHosts)
    {
        var hosts = allowedHosts?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
        if (hosts.Length == 0
            || hosts.Any(host =>
                host == "*"
                || host == "?"
                || host.StartsWith("*.", StringComparison.Ordinal)
                || host.Contains('*')
                || host.Contains('?')))
        {
            throw new InvalidOperationException(
                "Production AllowedHosts must contain explicit hosts; wildcards are not accepted.");
        }
    }

    /// <summary>Configurable Data Protection; no key material is stored in source or emitted.</summary>
    private static void ConfigureDataProtection(
        IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        // Canonical name shared by every instance; legacy DataProtection:KeyStoragePath
        // remains accepted for existing deployments. No path is invented or committed.
        var keyStoragePath = configuration["DataProtection:KeysDirectory"];
        if (string.IsNullOrWhiteSpace(keyStoragePath))
        {
            keyStoragePath = configuration["DataProtection:KeyStoragePath"];
        }

        var keysDirectoryProvided = !string.IsNullOrWhiteSpace(keyStoragePath);
        var developmentOrTesting = environment.IsDevelopment()
            || environment.IsEnvironment("Testing");
        // Kemra.Api.Tests registers isolated file keys in SmokeDataProtectionStartup from
        // KEMRA_SMOKE_DP_KEY_DIRECTORY. This test-only signal must not weaken real startup:
        // it is honored ONLY in the explicit Testing environment, never in Production.
        var smokeKeyPersistenceProvided = environment.IsEnvironment("Testing")
            && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("KEMRA_SMOKE_DP_KEY_DIRECTORY"));

        if (!keysDirectoryProvided && !developmentOrTesting && !smokeKeyPersistenceProvided)
        {
            throw new InvalidOperationException(
                "Data Protection keys directory is required outside Development/Testing. "
                + "Set DataProtection:KeysDirectory (or legacy DataProtection:KeyStoragePath) "
                + "to a secured, persistent, shared directory; no ephemeral fallback is permitted.");
        }

        var dataProtection = services.AddDataProtection();
        if (keysDirectoryProvided)
        {
            dataProtection.PersistKeysToFileSystem(Directory.CreateDirectory(keyStoragePath!.Trim()));
        }

        // A shared application name is required for cookies/CSRF across restarts and instances.
        dataProtection.SetApplicationName("Kemra");
    }

    /// <summary>
    /// Configures forwarded-header processing for deployments behind trusted reverse proxies/load balancers.
    /// Defaults preserve loopback-only trust. Explicit KnownProxies/KnownNetworks replace defaults to avoid
    /// widening trust accidentally.
    /// </summary>
    private static void ConfigureForwardedHeaders(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardLimit = 1;

            var knownProxies = configuration.GetSection("ForwardedHeaders:KnownProxies").Get<string[]>() ?? [];
            var knownNetworks = configuration.GetSection("ForwardedHeaders:KnownNetworks").Get<string[]>() ?? [];
            if (knownProxies.Length == 0 && knownNetworks.Length == 0)
            {
                return;
            }

            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();

            foreach (var proxy in knownProxies)
            {
                if (string.IsNullOrWhiteSpace(proxy) || !IPAddress.TryParse(proxy.Trim(), out var ip))
                {
                    throw new InvalidOperationException("ForwardedHeaders:KnownProxies contains an invalid IP address.");
                }

                options.KnownProxies.Add(ip);
            }

            foreach (var network in knownNetworks)
            {
                if (string.IsNullOrWhiteSpace(network)
                    || !System.Net.IPNetwork.TryParse(network.Trim(), out var ipNetwork))
                {
                    throw new InvalidOperationException("ForwardedHeaders:KnownNetworks contains an invalid network.");
                }

                options.KnownIPNetworks.Add(ipNetwork);
            }
        });
    }
}
